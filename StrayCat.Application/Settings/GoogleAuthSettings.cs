namespace StrayCat.Application.Settings
{
    public class GoogleAuthSettings
    {
        public string ClientId { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
        public string AllowedDomains { get; set; } = string.Empty;
        public string CallbackUri { get; set; } = string.Empty;

        /// <summary>The exact redirect URI registered with Google (unchanged from the legacy flow).</summary>
        public string RedirectUri => $"{CallbackUri.TrimEnd('/')}/auth/google/callback";
    }
}
