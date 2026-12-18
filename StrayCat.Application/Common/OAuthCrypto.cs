using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace StrayCat.Application.Common;

/// <summary>Crypto helpers for the OAuth transaction / handoff flow.</summary>
public static partial class OAuthCrypto
{
    /// <summary>Cryptographically random value encoded as base64url without padding.</summary>
    public static string RandomToken(int byteCount = 32) => Base64Url(RandomNumberGenerator.GetBytes(byteCount));

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>PKCE S256: base64url(SHA-256(ASCII(verifier))).</summary>
    public static string S256Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>Lowercase hex SHA-256 of the UTF-8 value; used as storage/lookup key for secrets.</summary>
    public static string Sha256Hex(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool FixedTimeEquals(string? a, string? b)
    {
        if (a is null || b is null) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }

    /// <summary>Frontend state: base64url, 43–128 chars.</summary>
    public static bool IsValidState(string? value) => value is not null && StatePattern().IsMatch(value);

    /// <summary>S256 challenge / 32-byte handoff code: exactly 43 base64url chars.</summary>
    public static bool IsValid43(string? value) => value is not null && Base64Url43Pattern().IsMatch(value);

    /// <summary>PKCE verifier per RFC 7636: 43–128 unreserved chars.</summary>
    public static bool IsValidVerifier(string? value) => value is not null && VerifierPattern().IsMatch(value);

    [GeneratedRegex("^[A-Za-z0-9_-]{43,128}\\z")]
    private static partial Regex StatePattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{43}\\z")]
    private static partial Regex Base64Url43Pattern();

    [GeneratedRegex("^[A-Za-z0-9._~-]{43,128}\\z")]
    private static partial Regex VerifierPattern();
}
