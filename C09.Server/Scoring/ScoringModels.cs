using System.Text.Json.Serialization;

namespace C09.Server.Scoring;

/// <summary>
/// Kết quả chấm phát âm toàn câu theo đúng giao kèo JSON của nhóm C09:
/// {"overall":78,"words":[{"word":"cat","score":80,"phonemes":[{"ph":"K","score":90,"status":"good","tip":""}]}]}
/// </summary>
public sealed class ScoringResult
{
    [JsonPropertyName("overall")]
    public int Overall { get; set; }

    [JsonPropertyName("words")]
    public List<WordScore> Words { get; set; } = new();
}

/// <summary>
/// Kết quả chấm phát âm của một từ.
/// </summary>
public sealed class WordScore
{
    [JsonPropertyName("word")]
    public string Word { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public int Score { get; set; }

    [JsonPropertyName("phonemes")]
    public List<PhonemeScore> Phonemes { get; set; } = new();
}

/// <summary>
/// Kết quả chấm phát âm của một âm vị (ARPAbet không dấu trọng âm).
/// </summary>
public sealed class PhonemeScore
{
    [JsonPropertyName("ph")]
    public string Ph { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public int Score { get; set; }

    /// <summary>
    /// Giá trị hợp lệ: "good" | "fair" | "bad".
    /// </summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = PhonemeStatus.Bad;

    [JsonPropertyName("tip")]
    public string Tip { get; set; } = string.Empty;
}

public static class PhonemeStatus
{
    public const string Good = "good";
    public const string Fair = "fair";
    public const string Bad = "bad";
}

/// <summary>
/// Exception chuẩn cho module chấm phát âm, mang kèm mã lỗi theo giao kèo WebSocket.
/// </summary>
public sealed class ScoringException : Exception
{
    public string Code { get; }

    public ScoringException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }
}

public static class ScoringErrorCodes
{
    public const string BadAudio = "BAD_AUDIO";
    public const string ScoringFailed = "SCORING_FAILED";
}
