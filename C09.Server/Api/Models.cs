using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace C09.Server.Api;

public sealed class ApiException : Exception
{
    public int StatusCode { get; }
    public string Detail { get; }

    public ApiException(int statusCode, string detail) : base(detail)
    {
        StatusCode = statusCode;
        Detail = detail;
    }
}

public sealed class RegisterRequest
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("password")]
    public string Password { get; set; } = string.Empty;

    [JsonPropertyName("full_name")]
    public string FullName { get; set; } = string.Empty;
}

public sealed class LoginRequest
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("password")]
    public string Password { get; set; } = string.Empty;
}

public sealed record UserPublic(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("full_name")] string FullName,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("created_at")] string CreatedAt);

public sealed record TokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("user")] UserPublic User);

public sealed class LessonCreateRequest
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("level")]
    public string? Level { get; set; } = "beginner";
}

public sealed class LessonUpdateRequest
{
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("level")]
    public string? Level { get; set; }
}

public sealed record LessonOut(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("created_at")] string CreatedAt,
    [property: JsonPropertyName("updated_at")] string UpdatedAt);

public sealed record DeleteLessonResponse(
    [property: JsonPropertyName("deleted")] bool Deleted,
    [property: JsonPropertyName("id")] int Id);

public sealed class PhonemeResult
{
    [JsonPropertyName("ph")]
    public string Ph { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public double Score { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("tip")]
    public string Tip { get; set; } = string.Empty;
}

public sealed class WordResult
{
    [JsonPropertyName("word")]
    public string Word { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public double Score { get; set; }

    [JsonPropertyName("phonemes")]
    public List<PhonemeResult> Phonemes { get; set; } = [];
}

public sealed class ScoringResult
{
    [JsonPropertyName("overall")]
    public double Overall { get; set; }

    [JsonPropertyName("words")]
    public List<WordResult> Words { get; set; } = [];
}

public sealed record SavedAttemptResult(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("user_id")] int UserId,
    [property: JsonPropertyName("lesson_id")] int LessonId,
    [property: JsonPropertyName("lesson_text")] string LessonText,
    [property: JsonPropertyName("lesson_level")] string LessonLevel,
    [property: JsonPropertyName("overall")] double Overall,
    [property: JsonPropertyName("words")] List<WordResult> Words,
    [property: JsonPropertyName("created_at")] string CreatedAt);

public sealed record AttemptOut(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("lesson_id")] int? LessonId,
    [property: JsonPropertyName("lesson_text")] string LessonText,
    [property: JsonPropertyName("lesson_level")] string LessonLevel,
    [property: JsonPropertyName("overall")] double Overall,
    [property: JsonPropertyName("words")] List<WordResult> Words,
    [property: JsonPropertyName("created_at")] string CreatedAt);

public sealed record PhonemeStatOut(
    [property: JsonPropertyName("ph")] string Ph,
    [property: JsonPropertyName("total_count")] int TotalCount,
    [property: JsonPropertyName("bad_count")] int BadCount,
    [property: JsonPropertyName("fair_count")] int FairCount,
    [property: JsonPropertyName("good_count")] int GoodCount,
    [property: JsonPropertyName("mispronounced_count")] int MispronouncedCount,
    [property: JsonPropertyName("error_rate")] double ErrorRate,
    [property: JsonPropertyName("avg_score")] double AvgScore,
    [property: JsonPropertyName("latest_tip")] string LatestTip);

public sealed record StatsOut(
    [property: JsonPropertyName("total_attempts")] int TotalAttempts,
    [property: JsonPropertyName("average_overall")] double AverageOverall,
    [property: JsonPropertyName("best_overall")] double BestOverall,
    [property: JsonPropertyName("latest_overall")] double? LatestOverall,
    [property: JsonPropertyName("weak_phonemes")] List<PhonemeStatOut> WeakPhonemes);

internal static partial class DomainValidators
{
    [GeneratedRegex("^[a-z0-9_.-]+$")]
    private static partial Regex UsernameRegex();

    public static string NormalizeAndValidateUsername(string? username)
    {
        var normalized = (username ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length is < 3 or > 50 || !UsernameRegex().IsMatch(normalized))
        {
            throw new ApiException(
                422,
                "username must be 3-50 characters using letters, digits, '_', '.', or '-'");
        }
        return normalized;
    }

    public static string ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password) ||
            password.Length is < 6 or > 128 ||
            string.IsNullOrWhiteSpace(password))
        {
            throw new ApiException(422, "password must be 6-128 non-blank characters");
        }
        return password;
    }

    public static string ValidateFullName(string? fullName)
    {
        var cleaned = (fullName ?? string.Empty).Trim();
        if (cleaned.Length > 100)
        {
            throw new ApiException(422, "full_name must be at most 100 characters");
        }
        return cleaned;
    }

    public static string CleanAndValidateLessonText(string? text)
    {
        var cleaned = string.Join(
            ' ',
            (text ?? string.Empty).Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length is < 1 or > 500)
        {
            throw new ApiException(422, "lesson text must be between 1 and 500 characters");
        }
        return cleaned;
    }

    public static string ValidateLessonLevel(string? level)
    {
        var normalized = (level ?? string.Empty).Trim().ToLowerInvariant();
        if (!ApiOptions.ValidLevels.Contains(normalized))
        {
            throw new ApiException(422, "level must be 'beginner', 'intermediate', or 'advanced'");
        }
        return normalized;
    }

    private static void ValidateScoreRange(double score, string fieldName)
    {
        if (double.IsNaN(score) || double.IsInfinity(score) || score < 0 || score > 100)
        {
            throw new ArgumentException($"{fieldName} must be between 0 and 100.");
        }
    }

    public static ScoringResult ValidateScoringResult(ScoringResult? result)
    {
        if (result is null)
        {
            throw new ArgumentException("Scoring result must not be null.");
        }

        ValidateScoreRange(result.Overall, "overall score");

        var normalizedWords = new List<WordResult>(result.Words?.Count ?? 0);
        if (result.Words is not null)
        {
            foreach (var word in result.Words)
            {
                if (word is null || string.IsNullOrWhiteSpace(word.Word))
                {
                    throw new ArgumentException("word must not be empty.");
                }
                if (word.Word.Trim().Length > 100)
                {
                    throw new ArgumentException("word exceeds maximum length of 100.");
                }
                ValidateScoreRange(word.Score, "word score");

                var normalizedPhonemes = new List<PhonemeResult>(word.Phonemes?.Count ?? 0);
                if (word.Phonemes is not null)
                {
                    foreach (var ph in word.Phonemes)
                    {
                        if (ph is null || string.IsNullOrWhiteSpace(ph.Ph))
                        {
                            throw new ArgumentException("phoneme symbol 'ph' must not be empty.");
                        }
                        if (ph.Ph.Trim().Length > 32)
                        {
                            throw new ArgumentException("phoneme symbol 'ph' exceeds 32 characters.");
                        }
                        ValidateScoreRange(ph.Score, "phoneme score");

                        var status = (ph.Status ?? string.Empty).Trim();
                        if (!ApiOptions.ValidPhonemeStatuses.Contains(status))
                        {
                            throw new ArgumentException("phoneme status must be 'good', 'fair', or 'bad'.");
                        }

                        var tip = (ph.Tip ?? string.Empty).Trim();
                        if (tip.Length > 500)
                        {
                            throw new ArgumentException("phoneme tip exceeds 500 characters.");
                        }

                        normalizedPhonemes.Add(new PhonemeResult
                        {
                            Ph = ph.Ph.Trim(),
                            Score = ph.Score,
                            Status = status,
                            Tip = tip
                        });
                    }
                }

                normalizedWords.Add(new WordResult
                {
                    Word = word.Word.Trim(),
                    Score = word.Score,
                    Phonemes = normalizedPhonemes
                });
            }
        }

        return new ScoringResult
        {
            Overall = result.Overall,
            Words = normalizedWords
        };
    }
}
