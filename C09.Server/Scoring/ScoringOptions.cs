namespace C09.Server.Scoring;

/// <summary>
/// Cấu hình cho module chấm phát âm C09.Server.Scoring.
/// </summary>
public sealed class ScoringOptions
{
    /// <summary>Định dạng âm thanh chuẩn theo giao kèo nhóm.</summary>
    public int ExpectedSampleRate { get; set; } = 16000;
    public int ExpectedChannels { get; set; } = 1;
    public int ExpectedBitsPerSample { get; set; } = 16;

    /// <summary>Độ dài tối thiểu và tối đa của âm thanh (giây).</summary>
    public double MinDurationSeconds { get; set; } = 0.25;
    public double MaxDurationSeconds { get; set; } = 15.0;

    /// <summary>Ngưỡng RMS phát hiện file im lặng hoặc quá nhỏ.</summary>
    public float SilenceRmsThreshold { get; set; } = 0.004f;

    /// <summary>Tỷ lệ mẫu bị clipping (|x| >= 0.99) vượt ngưỡng sẽ cảnh báo nhiễu/vỡ tiếng.</summary>
    public float MaxClippingRatio { get; set; } = 0.20f;

    /// <summary>Ngưỡng phân loại good / fair / bad (thang 0-100).</summary>
    public int GoodThreshold { get; set; } = 80;
    public int FairThreshold { get; set; } = 55;

    /// <summary>Đường dẫn tới file model wav2vec2 phoneme ONNX.</summary>
    public string ModelPath { get; set; } = Path.Combine("data", "models", "wav2vec2_phoneme.onnx");

    /// <summary>Đường dẫn tới file vocab.json xuất kèm từ Hugging Face model.</summary>
    public string VocabPath { get; set; } = Path.Combine("data", "models", "vocab.json");

    /// <summary>Đường dẫn tới file từ điển CMUdict (cmudict.txt).</summary>
    public string CmuDictPath { get; set; } = Path.Combine("data", "cmudict.txt");

    /// <summary>Tùy chọn gọi espeak-ng cho từ lạ (OOV) nếu máy có cài.</summary>
    public bool EnableEspeakFallback { get; set; } = false;

    /// <summary>
    /// Cho phép dùng bộ chấm điểm mô phỏng (acoustic-heuristic) khi chưa có file model .onnx,
    /// giúp test tích hợp pipeline & JSON mà không chặn cả nhóm. Mặc định false ở môi trường thật.
    /// </summary>
    public bool AllowFallbackWithoutModel { get; set; } = false;

    /// <summary>Phân loại trạng thái good/fair/bad từ điểm 0-100.</summary>
    public string Classify(int score)
    {
        if (score >= GoodThreshold) return PhonemeStatus.Good;
        if (score >= FairThreshold) return PhonemeStatus.Fair;
        return PhonemeStatus.Bad;
    }
}
