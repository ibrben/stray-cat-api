namespace StrayCat.Domain.Entities
{
    /// <summary>
    /// Server-side OAuth login transaction. Binds the provider authorization (state, PKCE, nonce)
    /// to the frontend transaction (state + handoff challenge) and to the single-use application
    /// handoff code issued after a successful provider callback.
    /// Values that are only ever compared are stored as SHA-256 hashes.
    /// </summary>
    public class OAuthTransaction
    {
        public Guid Id { get; set; }

        public string Provider { get; set; } = string.Empty;

        /// <summary>SHA-256 (hex) of the state sent to the provider.</summary>
        public string ProviderStateHash { get; set; } = string.Empty;

        /// <summary>PKCE verifier for the provider token request (must be sent verbatim to the provider).</summary>
        public string ProviderCodeVerifier { get; set; } = string.Empty;

        /// <summary>SHA-256 (hex) of the OIDC nonce sent to the provider.</summary>
        public string NonceHash { get; set; } = string.Empty;

        /// <summary>Frontend state, echoed back to the frontend callback and compared on exchange.</summary>
        public string FrontendState { get; set; } = string.Empty;

        /// <summary>base64url(SHA-256(handoff verifier)) supplied by the frontend.</summary>
        public string HandoffChallenge { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; }

        public DateTime ExpiresAt { get; set; }

        public DateTime? ProviderCallbackConsumedAt { get; set; }

        /// <summary>SHA-256 (hex) of the application handoff code.</summary>
        public string? HandoffCodeHash { get; set; }

        public int? HandoffUserId { get; set; }

        public DateTime? HandoffExpiresAt { get; set; }

        public DateTime? HandoffConsumedAt { get; set; }
    }
}
