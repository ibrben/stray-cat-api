using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StrayCat.Application.Common;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Settings;
using StrayCat.Infrastructure.Data;

namespace StrayCat.Application.Services;

public sealed class BookingExpirationService(
    StrayCatDbContext db,
    BookingService bookings,
    IOptions<BookingPaymentSettings> options,
    TimeProvider time,
    ILogger<BookingExpirationService> logger) : IBookingExpirationService
{
    private const long SweepLock = 726839105401;

    public async Task<BookingExpirationResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var result = new BookingExpirationResult { Disabled = !settings.ExpirationEnabled };
        if (result.Disabled) return result;
        // The scoped context owns a dedicated connection for the session-level advisory lock.
        await db.Database.OpenConnectionAsync(cancellationToken);
        var locked = false;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(settings.MaxRunDuration);
        var ct = budget.Token;
        try
        {
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = $"SELECT pg_try_advisory_lock({SweepLock})";
                locked = (bool)(await command.ExecuteScalarAsync(ct))!;
            }
            if (!locked) { result.AlreadyRunning = true; return result; }

            var now = time.GetUtcNow().UtcDateTime;
            var ids = await db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.WaitingForPayment &&
                    b.PaymentDueAt != null && b.PaymentDueAt <= now &&
                    (b.ExpirationNextAttemptAt == null || b.ExpirationNextAttemptAt <= now) &&
                    b.PaymentMethod == null && b.PaymentConfirmationId == null && b.CashConfirmedAt == null &&
                    b.CashConfirmedByUserId == null && !b.PaymentReviewRequired &&
                    b.AdditionalPaymentConfirmationId == null && b.LatePaymentConfirmationId == null)
                .OrderBy(b => b.PaymentDueAt).ThenBy(b => b.Id).Select(b => b.Id).Take(settings.BatchSize).ToListAsync(ct);
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                // Persist before network I/O so a run-budget timeout cannot repeatedly starve later candidates.
                await BackoffAsync(id, settings.RetryDelay, ct);
                result.Checked++;
                try
                {
                    var outcome = await bookings.ExpireBookingAsync(id, ct);
                    switch (outcome)
                    {
                        case BookingExpirationOutcome.Cancelled: result.Cancelled++; break;
                        case BookingExpirationOutcome.Confirmed: result.Confirmed++; break;
                        case BookingExpirationOutcome.ReviewRequired: result.ReviewRequired++; break;
                        case BookingExpirationOutcome.Deferred:
                            result.Deferred++;
                            await BackoffAsync(id, settings.RetryDelay, ct);
                            break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    result.Deferred++;
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException ||
                    ex is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    result.Failed++;
                    result.Deferred++;
                    // Do not log provider response bodies, checkout URLs or credentials.
                    logger.LogWarning("Payment verification deferred for booking {BookingId}: {FailureType}", id, ex.GetType().Name);
                    await BackoffAsync(id, settings.RetryDelay, ct);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
        {
            result.BudgetExhausted = true;
        }
        finally
        {
            try
            {
                if (locked && db.Database.GetDbConnection().State == ConnectionState.Open)
                {
                    await using var command = db.Database.GetDbConnection().CreateCommand();
                    command.CommandText = $"SELECT pg_advisory_unlock({SweepLock})";
                    await command.ExecuteScalarAsync(CancellationToken.None);
                }
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
        logger.LogInformation("Booking expiration completed: checked {Checked}, cancelled {Cancelled}, confirmed {Confirmed}, review {Review}, deferred {Deferred}, failed {Failed}, budget exhausted {BudgetExhausted}",
            result.Checked, result.Cancelled, result.Confirmed, result.ReviewRequired, result.Deferred, result.Failed, result.BudgetExhausted);
        return result;
    }

    private Task BackoffAsync(int id, TimeSpan delay, CancellationToken ct)
    {
        var next = time.GetUtcNow().UtcDateTime.Add(delay);
        return db.Bookings.Where(b => b.Id == id && b.Status == BookingStatus.WaitingForPayment)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.ExpirationNextAttemptAt, next), ct);
    }
}
