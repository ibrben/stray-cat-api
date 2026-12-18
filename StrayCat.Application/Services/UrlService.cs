using StrayCat.Application.Interfaces;
using StrayCat.Application.Settings;

namespace StrayCat.Application.Services
{
    public class UrlService : IUrlService
    {
        private readonly FrontendSettings _frontendSettings;
        private readonly GoogleAuthSettings _googleAuthSettings;

        public UrlService(FrontendSettings frontendSettings, GoogleAuthSettings googleAuthSettings)
        {
            _frontendSettings = frontendSettings;
            _googleAuthSettings = googleAuthSettings;
        }

        private string FrontendCallbackBase => $"{_frontendSettings.Url.TrimEnd('/')}/auth/callback";

        public string BuildFrontendCallbackUrl(string handoffCode, string frontendState)
        {
            return $"{FrontendCallbackBase}?code={Uri.EscapeDataString(handoffCode)}&state={Uri.EscapeDataString(frontendState)}";
        }

        public string BuildFrontendCallbackErrorUrl(string errorCode)
        {
            var safe = errorCode is OAuthCallbackErrors.AccessDenied or OAuthCallbackErrors.AccountInactive
                ? errorCode
                : OAuthCallbackErrors.AuthFailed;
            return $"{FrontendCallbackBase}?error={safe}";
        }

        public string BuildGoogleAuthUrl(string providerState, string codeChallenge, string nonce)
        {
            var scope = "openid email profile";

            return $"https://accounts.google.com/o/oauth2/v2/auth?" +
                $"client_id={Uri.EscapeDataString(_googleAuthSettings.ClientId)}&" +
                $"redirect_uri={Uri.EscapeDataString(_googleAuthSettings.RedirectUri)}&" +
                $"response_type=code&" +
                $"scope={Uri.EscapeDataString(scope)}&" +
                $"state={Uri.EscapeDataString(providerState)}&" +
                $"code_challenge={Uri.EscapeDataString(codeChallenge)}&" +
                $"code_challenge_method=S256&" +
                $"nonce={Uri.EscapeDataString(nonce)}&" +
                $"access_type=offline&" +
                $"prompt=consent";
        }
    }
}
