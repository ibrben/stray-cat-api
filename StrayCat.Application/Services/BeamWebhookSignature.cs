using System.Security.Cryptography;

namespace StrayCat.Application.Services;

public static class BeamWebhookSignature
{
    public static bool IsValid(byte[] body, string? signature, string? base64Key)
    {
        if (string.IsNullOrWhiteSpace(signature) || string.IsNullOrWhiteSpace(base64Key)) return false;
        try
        {
            var key = Convert.FromBase64String(base64Key);
            if (key.Length < 32) return false;
            var supplied = Convert.FromBase64String(signature);
            return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, body), supplied);
        }
        catch (FormatException) { return false; }
    }
}
