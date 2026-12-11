namespace StrayCat.Application.Settings;

public sealed class BookingPaymentSettings
{
    public const string SectionName = "BookingPayment";
    public bool ExpirationEnabled { get; set; } = true;
    public bool WorkerEnabled { get; set; } = true;
    public TimeSpan PaymentWindow { get; set; } = TimeSpan.FromDays(1);
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan MaxRunDuration { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMinutes(15);
    public int BatchSize { get; set; } = 100;
    public string ManualTriggerToken { get; set; } = "";

    public bool IsValid() => PaymentWindow > TimeSpan.Zero && PaymentWindow <= TimeSpan.FromDays(365)
        && SweepInterval > TimeSpan.Zero && SweepInterval <= TimeSpan.FromDays(1)
        && MaxRunDuration > TimeSpan.Zero && MaxRunDuration <= TimeSpan.FromMinutes(5)
        && RetryDelay > TimeSpan.Zero && RetryDelay <= TimeSpan.FromDays(1)
        && BatchSize is > 0 and <= 1000;
}
