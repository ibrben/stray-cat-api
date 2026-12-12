namespace StrayCat.Application.Interfaces
{
    /// <summary>
    /// Server-side OAuth transaction store: binds provider state/PKCE/nonce to the frontend transaction
    /// and issues/redeems single-use application handoff codes. Backed by a shared database table so it
    /// works across backend instances.
    /// </summary>
    public interface IOAuthTransactionService
    {
        Task<OAuthStartResult> StartAsync(string provider, string frontendState, string handoffChallenge, CancellationToken cancellationToken = default);

        /// <summary>Atomically consumes the transaction for a provider callback. Null if missing, unknown, expired or already used.</summary>
        Task<OAuthCallbackTransaction?> ConsumeProviderStateAsync(string provider, string? providerState, CancellationToken cancellationToken = default);

        /// <summary>Creates the opaque single-use handoff code (only its hash is stored).</summary>
        Task<string> IssueHandoffCodeAsync(Guid transactionId, int userId, CancellationToken cancellationToken = default);

        /// <summary>Atomically consumes a handoff code and verifies state, verifier (S256), provider and expiry.</summary>
        Task<HandoffRedemptionResult> RedeemHandoffAsync(string provider, string? code, string? state, string? verifier, CancellationToken cancellationToken = default);
    }

    public static class OAuthProviders
    {
        public const string Google = "google";
    }

    /// <summary>Values to send to the provider. Returned once; only the verifier is persisted (needed for the token request).</summary>
    public record OAuthStartResult(string ProviderState, string CodeChallenge, string Nonce);

    public record OAuthCallbackTransaction(Guid Id, string FrontendState, string ProviderCodeVerifier, string NonceHash);

    /// <summary>Sanitized reason codes for internal logging only; never returned to clients.</summary>
    public enum HandoffFailureReason
    {
        None,
        Malformed,
        UnknownCode,
        AlreadyUsed,
        Expired,
        ProviderMismatch,
        StateMismatch,
        VerifierMismatch
    }

    public record HandoffRedemptionResult(HandoffFailureReason Failure, int? UserId = null)
    {
        public bool Succeeded => Failure == HandoffFailureReason.None && UserId.HasValue;
    }
}
