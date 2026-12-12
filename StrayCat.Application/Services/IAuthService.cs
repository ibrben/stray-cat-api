using StrayCat.Application.DTOs;

namespace StrayCat.Application.Services
{
    public interface IAuthService
    {
        Task<LoginResponseDto?> LoginAsync(LoginRequestDto loginRequest);
        Task<UserDto?> GetUserByIdAsync(int userId);
        Task<bool> ValidateTokenAsync(string token);
        /// <summary>
        /// Exchanges a Google authorization code (with the stored PKCE verifier), validates the ID token
        /// including the nonce, and resolves the local user. Never issues an application session.
        /// </summary>
        Task<GoogleSignInResult> ResolveGoogleUserAsync(string code, string codeVerifier, string nonceHash, CancellationToken cancellationToken = default);
        /// <summary>Issues the application session for a user resolved by a completed, bound Google flow.</summary>
        Task<GoogleAuthResponseDto?> IssueGoogleSessionAsync(int userId);
        Task<UserDto?> GetUserByGoogleIdAsync(string googleId);
    }
}
