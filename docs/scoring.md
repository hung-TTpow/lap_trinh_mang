# Tài liệu module chấm phát âm (`C09.Server/Scoring`)

**Phụ trách:** Nguyễn Mạnh Hùng (`feature/scoring`)  
**Phạm vi:** `C09.Server/Scoring/`, `data/`, `docs/scoring.md`

---

## 1. Khảo sát phương pháp: GOP & wav2vec2 phoneme

### 1.1. Mô hình `wav2vec2` phoneme (ONNX Runtime)
* Theo [README.md](../README.md), server dùng **ASP.NET Core (.NET 10)** và chấm phát âm bằng **wav2vec2 chạy qua ONNX Runtime**.
* Mô hình khuyến nghị: `facebook/wav2vec2-lv-60-espeak-cv-ft` (Hugging Face), đầu ra là logits `[1, T, V]` ứng với các âm vị IPA.
* Lý do chọn:
  * Độ trễ thấp trên CPU khi xuất sang ONNX (có thể lượng tử hóa INT8).
  * Chỉ nạp mô hình **1 lần duy nhất** (lazy + thread-safe trong `PronunciationScorer`) để đáp ứng mục tiêu `< 3 giây` cho câu `~5 giây`.
  * Xuất độc lập không cần chạy server Python song song trong môi trường triển khai.

### 1.2. Thuật toán GOP (Goodness of Pronunciation) + Forced Alignment
1. Chuyển câu mẫu `text` sang danh sách từ và âm vị **ARPAbet** (không dấu trọng âm `0/1/2`).
2. Ánh xạ từng âm vị ARPAbet sang tập token IPA tương ứng trong `vocab.json` của mô hình.
3. Dùng quy hoạch động **Viterbi đơn điệu** căn chỉnh chuỗi khung thời gian `T` của ma trận `logProbs[T, V]` vào `N` âm vị mục tiêu.
4. Với mỗi âm vị $p$, tính điểm GOP trung bình trên các khung đã gán:
   $$\text{GOP}(p) = \frac{1}{|T_p|} \sum_{t \in T_p} \left( \log P(p \mid t) - \max_{q \neq \text{blank}} \log P(q \mid t) \right)$$
5. Kết hợp GOP trung bình và xác suất đỉnh quy đổi sang thang `0–100`:
   $$\text{score}(p) = \text{round}\left(0.65 \cdot 100 e^{\text{GOP}/4.2} + 0.35 \cdot 100 \cdot p_{\max}^{0.35}\right)$$

---

## 2. Bộ dữ liệu tham khảo & giấy phép

### 2.1. SpeechOcean762
* **Nội dung:** 5.000 câu tiếng Anh do người học không phải bản ngữ đọc, có điểm chấm thủ công bởi 5 chuyên gia ở mức câu, từ và âm vị (thang 0–2 ở mức âm vị, 0–10 ở mức từ/câu).
* **Tần số lấy mẫu:** 16 kHz, mono, WAV.
* **Giấy phép:** CC-BY-4.0 (cho phép sử dụng cho nghiên cứu và đồ án học thuật, cần ghi nguồn tác giả Zhang et al., Interspeech 2021).
* **Tuân thủ quy định nhóm:** Không nhận diện danh tính người nói; chỉ dùng dữ liệu công khai hoặc tự thu khi người đọc đồng ý.

### 2.2. Bộ mẫu đánh giá 50 câu của nhóm
* Danh sách 50 câu luyện mẫu tập trung vào các âm người Việt hay sai (`TH`, `DH`, `SH`, `ZH`, `CH`, `JH`, `R`, `L`, `V`, `Z`, âm cuối, cặp nguyên âm `IY/IH`, `UW/UH`, `AE/EH`) nằm tại [data/evaluation_scores.csv](../data/evaluation_scores.csv).
* Script tính **tương quan Pearson**, **MAE**, và **tỉ lệ khớp nhãn `good/fair/bad`**:
  ```bash
  python data/evaluate_teacher_correlation.py data/evaluation_scores.csv
  ```

---

## 3. Thống nhất định dạng âm thanh & ngưỡng chấm

* **Âm thanh đầu vào:** WAV PCM 16-bit little-endian, `16000 Hz`, mono, độ dài `0.25s – 15.0s`.
* **Kiểm tra lỗi âm thanh (`BAD_AUDIO`):**
  * File hỏng / sai header / sai sample rate / stereo / không phải 16-bit PCM.
  * Âm thanh im lặng hoặc quá nhỏ (`RMS < 0.004`).
  * Vỡ tiếng / nhiễu quá nặng (`clippingRatio > 20%`).
* **Ngưỡng phân loại:**
  * `good`: `80 – 100` (`tip` trả về chuỗi rỗng `""`)
  * `fair`: `55 – 79` (kèm gợi ý sửa bằng tiếng Việt)
  * `bad`: `0 – 54` (kèm gợi ý sửa chi tiết bằng tiếng Việt)

---

## 4. Những gì cần tải thêm khi clone repo về máy & xuất mô hình ONNX

> **Lưu ý:** File mô hình `.onnx` **không được đưa lên GitHub** vì dung lượng lớn (~300 MB–1.2 GB). Sau khi clone repo về máy, bạn cần tự tải/cài các thành phần dưới đây để chạy chấm phát âm thật:

### 4.1. Bắt buộc để build & chạy server
* **.NET 10 SDK**
* Khôi phục gói NuGet (sẽ tự tải `Microsoft.ML.OnnxRuntime`):
  ```bash
  dotnet restore
  ```

### 4.2. Bắt buộc để chấm giọng đọc thật (tải & xuất mô hình ONNX lần đầu)
* **Python 3.11** (chỉ cần để xuất model và chạy script đánh giá, server C# chạy độc lập).
* Cài các thư viện Python cần thiết:
  ```bash
  pip install torch transformers onnx onnxruntime
  ```
* Tải model `facebook/wav2vec2-lv-60-espeak-cv-ft` từ Hugging Face và xuất sang ONNX:
  ```bash
  python data/export_wav2vec2_onnx.py
  # Tùy chọn nhẹ hơn cho CPU (tạo thêm bản INT8):
  python data/export_wav2vec2_onnx.py --quantize
  ```
* Kiểm tra 2 file được tạo đúng vị trí:
  * `data/models/wav2vec2_phoneme.onnx`
  * `data/models/vocab.json`

### 4.3. Tùy chọn (không bắt buộc để chạy được)
* **Từ điển CMUdict đầy đủ (`data/cmudict.txt`):** Mở rộng độ phủ từ vựng tiếng Anh. Nếu chưa có file này, `TextToPhonemeConverter` tự dùng bộ từ điển lõi tích hợp sẵn + quy tắc G2P dự phòng.
* **`espeak-ng`:** Cài thêm trên hệ điều hành nếu muốn bật chế độ tra từ lạ `EnableEspeakFallback = true` trong `ScoringOptions`.

*(Nếu chỉ cần test luồng WebSocket/UI/API khi chưa kịp tải model ONNX, có thể đặt tạm `AllowFallbackWithoutModel = true` trong `ScoringOptions`.)*

---

## 5. Cách server gọi module `Scoring` (giao kèo C#)

Module **không chỉnh sửa** `Program.cs` của phần WebSocket. Khi tích hợp, server chỉ cần:

```csharp
using C09.Server.Scoring;

// Nạp 1 lần khi khởi động server (Singleton)
var scorer = new PronunciationScorer(new ScoringOptions
{
    ModelPath = "data/models/wav2vec2_phoneme.onnx",
    VocabPath = "data/models/vocab.json",
    CmuDictPath = "data/cmudict.txt"
});
scorer.TryWarmUp();

// Trong handler /ws sau khi lưu file WAV tạm:
try
{
    ScoringResult result = scorer.Score(tempWavPath, lessonText);
    // Trả về {"type":"result","data": result}
}
catch (ScoringException ex)
{
    // Trả về {"type":"error","code": ex.Code, "message": ex.Message}
}
```

### Cấu trúc JSON đầu ra (khớp giao kèo)
```json
{
  "overall": 78,
  "words": [
    {
      "word": "cat",
      "score": 80,
      "phonemes": [
        { "ph": "K", "score": 90, "status": "good", "tip": "" },
        { "ph": "AE", "score": 70, "status": "fair", "tip": "Nguyên âm /æ/: ..." },
        { "ph": "T", "score": 80, "status": "good", "tip": "" }
      ]
    }
  ]
}
```

---

## 6. Cấu trúc file đã xây dựng
| File | Chức năng |
|---|---|
| `C09.Server/Scoring/ScoringModels.cs` | Model JSON (`ScoringResult`, `WordScore`, `PhonemeScore`), `ScoringException` |
| `C09.Server/Scoring/ScoringOptions.cs` | Ngưỡng điểm, giới hạn WAV, đường dẫn model/vocab/CMUdict |
| `C09.Server/Scoring/WavReader.cs` | Đọc WAV PCM 16-bit 16kHz mono, kiểm tra im lặng/clipping, cắt lặng, chuẩn hóa |
| `C09.Server/Scoring/PhonemeTips.cs` | Ánh xạ ARPAbet ↔ IPA & gợi ý sửa phát âm tiếng Việt cho 39 âm vị |
| `C09.Server/Scoring/TextToPhonemeConverter.cs` | Đổi câu tiếng Anh → ARPAbet (CMUdict + từ điển lõi + espeak-ng/rule-based) |
| `C09.Server/Scoring/GopAligner.cs` | Viterbi Forced Alignment & tính điểm GOP 0–100 |
| `C09.Server/Scoring/OnnxWav2Vec2Model.cs` | Nạp & chạy suy luận ONNX Runtime, tính log-softmax `[T, V]` |
| `C09.Server/Scoring/PronunciationScorer.cs` | Lớp chính `Score(wavPath, text)` nạp model 1 lần |
| `data/export_wav2vec2_onnx.py` | Script Python tải & xuất wav2vec2 phoneme sang ONNX |
| `data/evaluate_teacher_correlation.py` | Script tính tương quan Pearson, MAE, tỉ lệ khớp với giáo viên |
| `data/evaluation_scores.csv` | Bộ 50 câu mẫu luyện phát âm phục vụ đánh giá |
| `data/scoring_tests/` | Bộ kiểm thử tự động (`13/13 PASS`) cho `WavReader`, `TextToPhonemeConverter`, `GopAligner`, `PronunciationScorer` |

---

## 7. Kết quả kiểm thử tự động

Chạy lệnh:
```bash
dotnet run --project data/scoring_tests
```

Kết quả đạt **`13 PASS, 0 FAIL`**:
* `WavReader` chấp nhận WAV chuẩn `16 kHz` mono `16-bit`, chặn đúng `BAD_AUDIO` với file im lặng, sai tần số (`8 kHz`), stereo, và clipping nặng.
* `TextToPhonemeConverter` tách từ và tra đúng ARPAbet (`think` → `TH IH NG K`, `this` → `DH IH S`, `cat` → `K AE T`).
* `GopAligner` phân biệt rõ đọc chuẩn và đọc cố tình sai (`k æ t`: `overall=99`, âm `T=99`, `tip=""` vs `k æ s`: `overall=73`, âm `T=20`, kèm gợi ý sửa tiếng Việt).
* `PronunciationScorer.ScoreToJson()` trả đúng JSON theo giao kèo nhóm.
