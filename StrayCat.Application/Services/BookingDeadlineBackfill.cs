using Microsoft.EntityFrameworkCore;
using StrayCat.Application.Common;
using StrayCat.Application.Settings;
using StrayCat.Infrastructure.Data;

namespace StrayCat.Application.Services;

public static class BookingDeadlineBackfill
{
    // Explicit rollout command: existing reservations receive one fresh payment window.
    // No provider calls or cancellations occur here; cleanup reconciles before releasing seats.
    public static Task<int> RunAsync(StrayCatDbContext db, BookingPaymentSettings settings, TimeProvider time, CancellationToken ct = default)
    {
        var deadline = time.GetUtcNow().UtcDateTime.Add(settings.PaymentWindow);
        return db.Bookings.Where(b => b.PaymentDueAt == null && b.Status == BookingStatus.WaitingForPayment &&
                b.PaymentMethod == null && b.PaymentConfirmationId == null && b.CashConfirmedAt == null &&
                b.CashConfirmedByUserId == null && !b.PaymentReviewRequired && b.AdditionalPaymentConfirmationId == null &&
                b.LatePaymentConfirmationId == null)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.PaymentDueAt, deadline), ct);
    }
}
