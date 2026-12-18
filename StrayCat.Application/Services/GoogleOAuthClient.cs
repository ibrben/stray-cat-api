using System.Text.Json;
using Google.Apis.Auth;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Settings;

namespace StrayCat.Application.Services
{
    public class GoogleOAuthClient : IGoogleOAuthClient
    {
        private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly GoogleAuthSettings _settings;

        public GoogleOAuthClient(IHttpClientFactory httpClientFactory, GoogleAuthSettings settings)
        {
            _httpClientFactory = httpClientFactory;
            _settings = settings;
        }

        public async Task<GoogleTokenResponseDto?> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken = default)
        {
            var parameters = new Dictionary<string, string>
            {
                {"code", code},
                {"client_id", _settings.ClientId},
                {"client_secret", _settings.ClientSecret},
                {"redirect_uri", _settings.RedirectUri},
                {"grant_type", "authorization_code"},
                {"code_verifier", codeVerifier}
            };

            var httpClient = _httpClientFactory.CreateClient();
            using var response = await httpClient.PostAsync(TokenEndpoint, new FormUrlEncodedContent(parameters), cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return JsonSerializer.Deserialize<GoogleTokenResponseDto>(json);
        }

        public async Task<GoogleJsonWebSignature.Payload?> ValidateIdTokenAsync(string idToken, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(idToken))
                return null;
            try
            {
                // Validates signature against Google's keys, issuer (accounts.google.com), audience and expiry.
                return await GoogleJsonWebSignature.ValidateAsync(idToken, new GoogleJsonWebSignature.ValidationSettings
                {
                    Audience = new[] { _settings.ClientId }
                });
            }
            catch (InvalidJwtException)
            {
                return null;
            }
        }
    }
}
