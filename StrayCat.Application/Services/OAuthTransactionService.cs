using Microsoft.EntityFrameworkCore;
using StrayCat.Application.Common;
using StrayCat.Application.Interfaces;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;

namespace StrayCat.Application.Services
{
    public class OAuthTransactionService : IOAuthTransactionService
    {
        public static readonly TimeSpan TransactionLifetime = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan HandoffLifetime = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan CleanupGrace = TimeSpan.FromHours(1);

        private readonly StrayCatDbContext _context;
        private readonly TimeProvider _time;

        public OAuthTransactionService(StrayCatDbContext context, TimeProvider time)
        {
            _context = context;
            _time = time;
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        public async Task<OAuthStartResult> StartAsync(string provider, string frontendState, string handoffChallenge, CancellationToken cancellationToken = default)
        {
            if (!OAuthCrypto.IsValidState(frontendState) || !OAuthCrypto.IsValid43(handoffChallenge))
                throw new ArgumentException("Invalid OAuth transaction parameters.");

            var now = Now;
            // Opportunistic cleanup of long-expired transactions.
            var cutoff = now - CleanupGrace;
            await _context.OAuthTransactions.Where(t => t.ExpiresAt < cutoff).ExecuteDeleteAsync(cancellationToken);

            var providerState = OAuthCrypto.RandomToken(32);
            var codeVerifier = OAuthCrypto.RandomToken(32);
            var nonce = OAuthCrypto.RandomToken(32);

            _context.OAuthTransactions.Add(new OAuthTransaction
            {
                Id = Guid.NewGuid(),
                Provider = provider,
                ProviderStateHash = OAuthCrypto.Sha256Hex(providerState),
                ProviderCodeVerifier = codeVerifier,
                NonceHash = OAuthCrypto.Sha256Hex(nonce),
                FrontendState = frontendState,
                HandoffChallenge = handoffChallenge,
                CreatedAt = now,
                ExpiresAt = now + TransactionLifetime
            });
            await _context.SaveChangesAsync(cancellationToken);

            return new OAuthStartResult(providerState, OAuthCrypto.S256Challenge(codeVerifier), nonce);
        }

        public async Task<OAuthCallbackTransaction?> ConsumeProviderStateAsync(string provider, string? providerState, CancellationToken cancellationToken = default)
        {
            if (!OAuthCrypto.IsValid43(providerState))
                return null;

            var hash = OAuthCrypto.Sha256Hex(providerState!);
            var now = Now;

            // Conditional UPDATE: at most one caller can consume a given provider state.
            var consumed = await _context.OAuthTransactions
                .Where(t => t.ProviderStateHash == hash && t.Provider == provider &&
                            t.ProviderCallbackConsumedAt == null && t.ExpiresAt > now)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.ProviderCallbackConsumedAt, now), cancellationToken);
            if (consumed != 1)
                return null;

            var transaction = await _context.OAuthTransactions.AsNoTracking()
                .SingleAsync(t => t.ProviderStateHash == hash, cancellationToken);
            return new OAuthCallbackTransaction(transaction.Id, transaction.FrontendState, transaction.ProviderCodeVerifier, transaction.NonceHash);
        }

        public async Task<string> IssueHandoffCodeAsync(Guid transactionId, int userId, CancellationToken cancellationToken = default)
        {
            var code = OAuthCrypto.RandomToken(32);
            var hash = OAuthCrypto.Sha256Hex(code);
            var expiresAt = Now + HandoffLifetime;

            var updated = await _context.OAuthTransactions
                .Where(t => t.Id == transactionId && t.ProviderCallbackConsumedAt != null && t.HandoffCodeHash == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(t => t.HandoffCodeHash, hash)
                    .SetProperty(t => t.HandoffUserId, userId)
                    .SetProperty(t => t.HandoffExpiresAt, expiresAt), cancellationToken);
            if (updated != 1)
                throw new InvalidOperationException("OAuth transaction is not eligible for a handoff code.");

            return code;
        }

        public async Task<HandoffRedemptionResult> RedeemHandoffAsync(string provider, string? code, string? state, string? verifier, CancellationToken cancellationToken = default)
        {
            if (!OAuthCrypto.IsValid43(code))
                return new(HandoffFailureReason.Malformed);

            var hash = OAuthCrypto.Sha256Hex(code!);
            var now = Now;

            // Consume first (single attempt per code): a conditional UPDATE guarantees that concurrent
            // redemptions yield at most one consumer; any failure below (including a missing or
            // malformed state/verifier) still burns the code.
            var consumed = await _context.OAuthTransactions
                .Where(t => t.HandoffCodeHash == hash && t.HandoffConsumedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.HandoffConsumedAt, now), cancellationToken);

            var transaction = await _context.OAuthTransactions.AsNoTracking()
                .SingleOrDefaultAsync(t => t.HandoffCodeHash == hash, cancellationToken);
            if (transaction == null)
                return new(HandoffFailureReason.UnknownCode);
            if (consumed != 1)
                return new(HandoffFailureReason.AlreadyUsed);
            if (!OAuthCrypto.IsValidState(state) || !OAuthCrypto.IsValidVerifier(verifier))
                return new(HandoffFailureReason.Malformed);
            if (transaction.HandoffExpiresAt is not { } expiresAt || expiresAt <= now || transaction.HandoffUserId is null)
                return new(HandoffFailureReason.Expired);
            if (!OAuthCrypto.FixedTimeEquals(transaction.Provider, provider))
                return new(HandoffFailureReason.ProviderMismatch);
            if (!OAuthCrypto.FixedTimeEquals(transaction.FrontendState, state))
                return new(HandoffFailureReason.StateMismatch);
            if (!OAuthCrypto.FixedTimeEquals(transaction.HandoffChallenge, OAuthCrypto.S256Challenge(verifier!)))
                return new(HandoffFailureReason.VerifierMismatch);

            return new(HandoffFailureReason.None, transaction.HandoffUserId);
        }
    }
}
