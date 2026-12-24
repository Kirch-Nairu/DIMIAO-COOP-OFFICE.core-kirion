using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DiCoPro.Modules.PlatformTenancy.Domain;

/// <summary>
/// Offline RFC 6238 Time-Based One-Time Password (TOTP) compatible with Google Authenticator,
/// Microsoft Authenticator, and standard RFC 6238 apps (HMAC-SHA1, 6 digits, 30-second window).
/// Zero internet connectivity required for local cooperative LAN installations.
/// </summary>
public static class TotpAuthenticator
{
    public const int TimeStepSeconds = 30;
    public const int CodeDigits = 6;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string GenerateBase32Secret(int byteLength = 20)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return ToBase32(bytes);
    }

    public static string BuildOtpAuthUri(string issuer, string accountName, string base32Secret)
    {
        var encIssuer = Uri.EscapeDataString(issuer.Trim());
        var encAccount = Uri.EscapeDataString(accountName.Trim());
        return $"otpauth://totp/{encIssuer}:{encAccount}?secret={base32Secret}&issuer={encIssuer}&algorithm=SHA1&digits={CodeDigits}&period={TimeStepSeconds}";
    }

    public static string ComputeCode(string base32Secret, DateTimeOffset utcTimestamp) =>
        ComputeCodeForStep(FromBase32(base32Secret), GetTimeStep(utcTimestamp));

    public static long GetTimeStep(DateTimeOffset utcTimestamp) =>
        utcTimestamp.ToUnixTimeSeconds() / TimeStepSeconds;

    /// <summary>
    /// Verifies a 6-digit TOTP code across [-1, 0, +1] 30-second steps and returns the matched time step
    /// so callers can enforce single-use replay protection (matchedStep > lastUsedStep).
    /// </summary>
    public static bool TryVerifyCode(
        string base32Secret,
        string? suppliedCode,
        DateTimeOffset utcNow,
        long? lastUsedStep,
        out long matchedStep)
    {
        matchedStep = 0;
        if (string.IsNullOrWhiteSpace(base32Secret) || string.IsNullOrWhiteSpace(suppliedCode))
        {
            return false;
        }

        var normalized = suppliedCode.Trim().Replace(" ", string.Empty).Replace("-", string.Empty);
        if (normalized.Length != CodeDigits || !normalized.All(char.IsAsciiDigit))
        {
            return false;
        }

        var secretBytes = FromBase32(base32Secret);
        var currentStep = GetTimeStep(utcNow);
        var suppliedBytes = Encoding.ASCII.GetBytes(normalized);

        for (var offset = -1; offset <= 1; offset++)
        {
            var candidateStep = currentStep + offset;
            if (lastUsedStep.HasValue && candidateStep <= lastUsedStep.Value)
            {
                continue;
            }

            var expected = ComputeCodeForStep(secretBytes, candidateStep);
            if (CryptographicOperations.FixedTimeEquals(suppliedBytes, Encoding.ASCII.GetBytes(expected)))
            {
                matchedStep = candidateStep;
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<string> GenerateRecoveryCodes(int count = 8)
    {
        var codes = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var hex = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToUpperInvariant();
            codes.Add($"{hex[..5]}-{hex[5..]}");
        }

        return codes;
    }

    private static string ComputeCodeForStep(byte[] secretBytes, long timeStep)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, timeStep);

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(secretBytes, counter, hash);

        var offset = hash[^1] & 0x0F;
        var binary =
            ((hash[offset] & 0x7F) << 24) |
            ((hash[offset + 1] & 0xFF) << 16) |
            ((hash[offset + 2] & 0xFF) << 8) |
            (hash[offset + 3] & 0xFF);

        var otp = binary % 1_000_000;
        return otp.ToString("D6");
    }

    public static string ToBase32(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bitsLeft = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                sb.Append(Base32Alphabet[(buffer >> bitsLeft) & 0x1F]);
            }
        }

        if (bitsLeft > 0)
        {
            sb.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        }

        return sb.ToString();
    }

    public static byte[] FromBase32(string base32)
    {
        var clean = base32.Trim().TrimEnd('=').Replace(" ", string.Empty).Replace("-", string.Empty).ToUpperInvariant();
        var output = new List<byte>(clean.Length * 5 / 8);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var c in clean)
        {
            var idx = Base32Alphabet.IndexOf(c);
            if (idx < 0)
            {
                throw new FormatException($"Invalid Base32 character '{c}'.");
            }

            buffer = (buffer << 5) | idx;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                output.Add((byte)((buffer >> bitsLeft) & 0xFF));
            }
        }

        return output.ToArray();
    }
}
