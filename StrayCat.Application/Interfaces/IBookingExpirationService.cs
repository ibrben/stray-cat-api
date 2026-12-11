namespace StrayCat.Application.Interfaces;

public interface IBookingExpirationService
{
    Task<BookingExpirationResult> RunAsync(CancellationToken cancellationToken = default);
}

public sealed class BookingExpirationResult
{
    public bool Disabled { get; set; }
    public bool AlreadyRunning { get; set; }
    public bool BudgetExhausted { get; set; }
    public int Checked { get; set; }
    public int Cancelled { get; set; }
    public int Confirmed { get; set; }
    public int ReviewRequired { get; set; }
    public int Deferred { get; set; }
    public int Failed { get; set; }
}

public enum BookingExpirationOutcome { Skipped, Cancelled, Confirmed, ReviewRequired, Deferred }
