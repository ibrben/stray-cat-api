using Google.Apis.Auth;
using StrayCat.Application.DTOs;

namespace StrayCat.Application.Interfaces
{
    /// <summary>Thin wrapper over Google's token endpoint and ID token validation (mockable in tests).</summary>
    public interface IGoogleOAuthClient
    {
        /// <summary>Exchanges an authorization code using the PKCE verifier; returns null when Google rejects it.</summary>
        Task<GoogleTokenResponseDto?> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken = default);

        /// <summary>Validates signature, issuer, audience and expiry; returns null when invalid.</summary>
        Task<GoogleJsonWebSignature.Payload?> ValidateIdTokenAsync(string idToken, CancellationToken cancellationToken = default);
    }
}
