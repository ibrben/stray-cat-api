namespace StrayCat.Application.Interfaces
{
    public interface IUrlService
    {
        /// <summary>Frontend callback carrying only the opaque handoff code and the frontend state. Never a token.</summary>
        string BuildFrontendCallbackUrl(string handoffCode, string frontendState);

        /// <summary>Frontend callback carrying only a fixed, generic error code.</summary>
        string BuildFrontendCallbackErrorUrl(string errorCode);

        string BuildGoogleAuthUrl(string providerState, string codeChallenge, string nonce);
    }

    /// <summary>Generic error codes allowed on the frontend callback.</summary>
    public static class OAuthCallbackErrors
    {
        public const string AccessDenied = "access_denied";
        public const string AuthFailed = "auth_failed";
        public const string AccountInactive = "account_inactive";
    }
}
