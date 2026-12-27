"""
Xuất mô hình wav2vec2 phoneme từ Hugging Face sang định dạng ONNX để chạy trong C# (C09.Server/Scoring).

Mặc định dùng: facebook/wav2vec2-lv-60-espeak-cv-ft (đầu ra là chuỗi âm vị IPA tương thích với PhonemeTips.ArpabetToIpa).
Cách chạy:
    pip install torch transformers onnx onnxruntime
    python data/export_wav2vec2_onnx.py

Kết quả tạo ra:
    data/models/wav2vec2_phoneme.onnx
    data/models/vocab.json
"""

from pathlib import Path
import json
import argparse
import torch
from transformers import AutoProcessor, AutoModelForCTC


def export_model(model_id: str, output_dir: Path, quantize: bool = False) -> None:
    output_dir.mkdir(parents=True, exist_ok=True)
    onnx_path = output_dir / "wav2vec2_phoneme.onnx"
    vocab_path = output_dir / "vocab.json"

    print(f"[1/4] Đang tải processor & model: {model_id} ...")
    processor = AutoProcessor.from_pretrained(model_id)
    model = AutoModelForCTC.from_pretrained(model_id)
    model.eval()

    print(f"[2/4] Đang lưu vocab.json -> {vocab_path}")
    vocab = processor.tokenizer.get_vocab()
    vocab_path.write_text(json.dumps(vocab, ensure_ascii=False, indent=2), encoding="utf-8")

    print(f"[3/4] Đang xuất ONNX -> {onnx_path}")
    dummy_input = torch.randn(1, 16000, dtype=torch.float32)  # 1 giây @ 16 kHz

    torch.onnx.export(
        model,
        dummy_input,
        str(onnx_path),
        input_names=["input_values"],
        output_names=["logits"],
        dynamic_axes={
            "input_values": {0: "batch_size", 1: "sequence_length"},
            "logits": {0: "batch_size", 1: "time_steps"},
        },
        opset_version=14,
    )

    if quantize:
        from onnxruntime.quantization import quantize_dynamic, QuantType

        quant_path = output_dir / "wav2vec2_phoneme_int8.onnx"
        print(f"[3.5/4] Đang lượng tử hóa INT8 -> {quant_path}")
        quantize_dynamic(str(onnx_path), str(quant_path), weight_type=QuantType.QInt8)
        print(f"    -> Đã tạo model nhẹ hơn: {quant_path}")

    print("[4/4] Hoàn tất! Kiểm tra file:")
    print(f"  - Model: {onnx_path} ({onnx_path.stat().st_size / (1024 * 1024):.1f} MB)")
    print(f"  - Vocab: {vocab_path} ({len(vocab)} tokens)")


def main() -> None:
    parser = argparse.ArgumentParser(description="Export wav2vec2 phoneme model to ONNX for C09.Server")
    parser.add_argument("--model", default="facebook/wav2vec2-lv-60-espeak-cv-ft", help="Tên model Hugging Face")
    parser.add_argument("--out", default="data/models", help="Thư mục lưu file ONNX và vocab.json")
    parser.add_argument("--quantize", action="store_true", help="Tạo thêm bản INT8 nhẹ hơn cho CPU")
    args = parser.parse_args()
    export_model(args.model, Path(args.out), quantize=args.quantize)


if __name__ == "__main__":
    main()
