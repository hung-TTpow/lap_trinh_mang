using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace C09.Server.Api;

public sealed record TokenPayload(int UserId, string Username, string Role, long ExpiresAt);

/// <summary>
/// Password hashing (PBKDF2-HMAC-SHA256) and HS256 JWT token utilities.
/// </summary>
public static class SecurityService
{
    public const string Pbkdf2Algorithm = "pbkdf2_sha256";
    public const int Pbkdf2Iterations = 600_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string HashPassword(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var digest = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            HashBytes);

        return $"{Pbkdf2Algorithm}${Pbkdf2Iterations}${Base64UrlEncode(salt)}${Base64UrlEncode(digest)}";
    }

    public static bool VerifyPassword(string password, string passwordHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(passwordHash))
        {
            return false;
        }

        var parts = passwordHash.Split('$', 4);
        if (parts.Length != 4 || parts[0] != Pbkdf2Algorithm)
        {
            return false;
        }

        if (!int.TryParse(parts[1], out var iterations) || iterations <= 0)
        {
            return false;
        }

        try
        {
            var salt = Base64UrlDecode(parts[2]);
            var expected = Base64UrlDecode(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expected.Length);

            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    public static string CreateAccessToken(
        int userId,
        string username,
        string role,
        ApiOptions options,
        int? ttlSecondsOverride = null)
    {
        var secret = options.GetValidatedJwtSecret();
        var ttl = ttlSecondsOverride ?? options.TokenTtlSeconds;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var exp = now + ttl;

        var headerJson = JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" });
        var payloadJson = JsonSerializer.Serialize(new
        {
            sub = userId.ToString(),
            uid = userId,
            username,
            role,
            iat = now,
            exp
        });

        var headerB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        var payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = $"{headerB64}.{payloadB64}";
        var sigBytes = ComputeHmacSha256(signingInput, secret);
        return $"{signingInput}.{Base64UrlEncode(sigBytes)}";
    }

    public static TokenPayload? DecodeAccessToken(string? token, ApiOptions options)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var parts = token.Trim().Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        var secret = options.GetValidatedJwtSecret();
        var signingInput = $"{parts[0]}.{parts[1]}";

        // Reject non-ASCII tokens cleanly before signature comparison
        foreach (var ch in signingInput)
        {
            if (ch > 0x7F)
            {
                return null;
            }
        }

        try
        {
            var expectedSig = ComputeHmacSha256(signingInput, secret);
            var actualSig = Base64UrlDecode(parts[2]);
            if (!CryptographicOperations.FixedTimeEquals(actualSig, expectedSig))
            {
                return null;
            }

            using var headerDoc = JsonDocument.Parse(Base64UrlDecode(parts[0]));
            if (!headerDoc.RootElement.TryGetProperty("alg", out var algProp) ||
                algProp.ValueKind != JsonValueKind.String ||
                algProp.GetString() != "HS256")
            {
                return null;
            }

            using var payloadDoc = JsonDocument.Parse(Base64UrlDecode(parts[1]));
            var root = payloadDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("exp", out var expProp) ||
                expProp.ValueKind != JsonValueKind.Number ||
                !expProp.TryGetInt64(out var exp))
            {
                return null;
            }

            if (exp <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                return null;
            }

            int userId;
            if (root.TryGetProperty("uid", out var uidProp) &&
                uidProp.ValueKind == JsonValueKind.Number &&
                uidProp.TryGetInt32(out var parsedUid))
            {
                userId = parsedUid;
            }
            else if (root.TryGetProperty("sub", out var subProp) &&
                     subProp.ValueKind == JsonValueKind.String &&
                     int.TryParse(subProp.GetString(), out var parsedSub))
            {
                userId = parsedSub;
            }
            else
            {
                return null;
            }

            var username = root.TryGetProperty("username", out var uProp) && uProp.ValueKind == JsonValueKind.String
                ? uProp.GetString() ?? string.Empty
                : string.Empty;
            var role = root.TryGetProperty("role", out var rProp) && rProp.ValueKind == JsonValueKind.String
                ? rProp.GetString() ?? string.Empty
                : string.Empty;

            return new TokenPayload(userId, username, role, exp);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ComputeHmacSha256(string signingInput, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return hmac.ComputeHash(Encoding.ASCII.GetBytes(signingInput));
    }

    private static string Base64UrlEncode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static byte[] Base64UrlDecode(string input)
    {
        var base64 = input.Replace('-', '+').Replace('_', '/');
        var padding = (4 - base64.Length % 4) % 4;
        if (padding > 0)
        {
            base64 = base64.PadRight(base64.Length + padding, '=');
        }
        return Convert.FromBase64String(base64);
    }
}
