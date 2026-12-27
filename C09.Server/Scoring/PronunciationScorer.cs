using System.Text.Json;

namespace C09.Server.Scoring;

/// <summary>
/// Interface chính cho server gọi chấm phát âm (khớp hàm score(wav_path, text) trong giao kèo).
/// </summary>
public interface IPronunciationScorer : IDisposable
{
    bool IsModelLoaded { get; }
    ScoringResult Score(string wavPath, string text);
    string ScoreToJson(string wavPath, string text);
}

/// <summary>
/// Bộ chấm phát âm tiếng Anh theo từng âm vị (GOP + wav2vec2 ONNX).
/// Nạp mô hình ONNX một lần duy nhất (lazy + thread-safe) để đảm bảo tốc độ phản hồi dưới 3 giây.
/// </summary>
public sealed class PronunciationScorer : IPronunciationScorer
{
    private readonly ScoringOptions _options;
    private readonly TextToPhonemeConverter _g2p;
    private readonly GopAligner _aligner;
    private readonly object _initLock = new();
    private OnnxWav2Vec2Model? _model;
    private bool _disposed;

    public bool IsModelLoaded => _model != null;

    public PronunciationScorer(ScoringOptions? options = null)
    {
        _options = options ?? new ScoringOptions();
        _g2p = new TextToPhonemeConverter(_options.CmuDictPath, _options.EnableEspeakFallback);
        _aligner = new GopAligner(_options);
    }

    /// <summary>
    /// Chủ động nạp mô hình ONNX sớm khi khởi động server để lần chấm đầu tiên không bị trễ.
    /// </summary>
    public bool TryWarmUp()
    {
        try
        {
            EnsureModelLoaded();
            return _model != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Chấm điểm phát âm của file WAV theo câu mẫu text.
    /// </summary>
    public ScoringResult Score(string wavPath, string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ScoringException(ScoringErrorCodes.ScoringFailed, "Câu mẫu (text) không được để trống.");
        }

        // 1. Đọc & kiểm tra định dạng WAV, độ dài, im lặng, clipping/nhiễu
        var audio = WavReader.ReadAndValidate(wavPath, _options);

        // 2. Chuyển câu mẫu sang danh sách từ & âm vị ARPAbet
        var targetWords = _g2p.Convert(text);
        if (targetWords.Count == 0)
        {
            throw new ScoringException(ScoringErrorCodes.ScoringFailed, "Không tách được từ hợp lệ từ câu mẫu.");
        }

        // 3. Cắt khoảng lặng đầu/đuôi và chuẩn hóa biên độ cho wav2vec2
        float[] trimmed = WavReader.TrimSilence(audio.Samples, audio.SampleRate);
        float[] normalized = WavReader.NormalizeForWav2Vec2(trimmed);

        // 4. Nạp model ONNX một lần (nếu có) và chạy GOP
        var model = EnsureModelLoaded();
        if (model != null)
        {
            try
            {
                float[,] logProbs = model.ComputeLogProbs(normalized);
                return _aligner.AlignAndScore(logProbs, targetWords, model.TokenToId, model.BlankId);
            }
            catch (ScoringException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ScoringException(ScoringErrorCodes.ScoringFailed, $"Lỗi khi chạy mô hình chấm điểm: {ex.Message}", ex);
            }
        }

        // 5. Fallback chỉ dùng khi bật AllowFallbackWithoutModel = true để test pipeline/UI khi chưa tải file .onnx
        if (_options.AllowFallbackWithoutModel)
        {
            return ScoreAcousticFallback(audio, targetWords);
        }

        throw new ScoringException(
            ScoringErrorCodes.ScoringFailed,
            $"Chưa có file mô hình ONNX tại '{_options.ModelPath}' hoặc '{_options.VocabPath}'. Hãy chạy script data/export_wav2vec2_onnx.py để xuất mô hình.");
    }

    public string ScoreToJson(string wavPath, string text)
    {
        var result = Score(wavPath, text);
        return JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    private OnnxWav2Vec2Model? EnsureModelLoaded()
    {
        if (_model != null) return _model;

        lock (_initLock)
        {
            if (_model != null) return _model;

            if (!File.Exists(_options.ModelPath) || !File.Exists(_options.VocabPath))
            {
                return null;
            }

            _model = new OnnxWav2Vec2Model(_options.ModelPath, _options.VocabPath);
            return _model;
        }
    }

    /// <summary>
    /// Chế độ mô phỏng dựa trên năng lượng âm thanh (RMS/độ dài) CHỈ dùng để test tích hợp JSON
    /// khi chưa đặt file model ONNX. Không dùng để đánh giá độ chính xác thật.
    /// </summary>
    private ScoringResult ScoreAcousticFallback(AudioData audio, IReadOnlyList<WordPhonemes> targetWords)
    {
        int baseScore = (int)Math.Clamp(60 + Math.Min(audio.Rms * 180f, 30f), 40, 90);
        var words = new List<WordScore>(targetWords.Count);
        int totalSum = 0;
        int totalCount = 0;

        foreach (var wp in targetWords)
        {
            var phonemeScores = new List<PhonemeScore>(wp.Phonemes.Count);
            foreach (var ph in wp.Phonemes)
            {
                // Giữ ổn định theo âm vị + dữ liệu để test lặp lại được
                int delta = ((ph.GetHashCode() & 0x7FFFFFFF) % 21) - 10;
                int score = Math.Clamp(baseScore + delta, 0, 100);
                string status = _options.Classify(score);

                phonemeScores.Add(new PhonemeScore
                {
                    Ph = ph,
                    Score = score,
                    Status = status,
                    Tip = PhonemeTips.GetTip(ph, status)
                });
                totalSum += score;
                totalCount++;
            }

            words.Add(new WordScore
            {
                Word = wp.Word,
                Score = phonemeScores.Count > 0 ? (int)Math.Round(phonemeScores.Average(p => p.Score)) : 0,
                Phonemes = phonemeScores
            });
        }

        return new ScoringResult
        {
            Overall = totalCount > 0 ? (int)Math.Round((double)totalSum / totalCount) : 0,
            Words = words
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _model?.Dispose();
        _disposed = true;
    }
}
