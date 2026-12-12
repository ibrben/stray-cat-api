using System.Text.Json.Serialization;

namespace StrayCat.Application.DTOs
{
    public class LoginRequestDto
    {
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }

    public class LoginResponseDto
    {
        public string Token { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public UserDto User { get; set; } = new();
    }

    public class UserDto
    {
        public int Id { get; set; }
        public string Email { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string AvatarInitial { get; set; } = string.Empty;
        public string? ProfilePictureUrl { get; set; }
        public string? MobilePhone { get; set; }
        public bool AllowMobileSharing { get; set; }
        public bool IsVerified { get; set; }
        public bool IsActive { get; set; }
        public bool AcceptCash { get; set; }
    }

    // Google Authentication DTOs

    /// <summary>Body of POST /auth/google/exchange. Carries the application handoff code, never a Google code.</summary>
    public class GoogleExchangeRequestDto
    {
        public string Code { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string Verifier { get; set; } = string.Empty;
    }

    public enum GoogleSignInStatus
    {
        Success,
        AccountInactive,
        Failed
    }

    public record GoogleSignInResult(GoogleSignInStatus Status, int? UserId = null);

    public class GoogleTokenResponseDto
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;
        [JsonPropertyName("refresh_token")]
        public string RefreshToken { get; set; } = string.Empty;
        [JsonPropertyName("id_token")]
        public string Id_token { get; set; } = string.Empty;
        [JsonPropertyName("token_type")]
        public string TokenType { get; set; } = string.Empty;
        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
        [JsonPropertyName("scope")]
        public string Scope { get; set; } = string.Empty;
    }

    public class GoogleUserInfoDto
    {
        public string Id { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Picture { get; set; }
        public bool Verified_email { get; set; }
    }

    public class GoogleAuthResponseDto
    {
        public string Token { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public UserDto User { get; set; } = new();
    }
}
