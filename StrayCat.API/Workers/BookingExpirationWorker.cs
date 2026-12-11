using Microsoft.Extensions.Options;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Settings;

namespace StrayCat.API.Workers;

public sealed class BookingExpirationWorker(
    IServiceScopeFactory scopes,
    IOptions<BookingPaymentSettings> options,
    TimeProvider time,
    ILogger<BookingExpirationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.ExpirationEnabled || !options.Value.WorkerEnabled) return;
        logger.LogInformation("Booking expiration worker enabled; sweep interval {Interval}", options.Value.SweepInterval);
        using var timer = new PeriodicTimer(options.Value.SweepInterval, time);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IBookingExpirationService>().RunAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    logger.LogError("Booking expiration sweep failed ({FailureType}); retrying on the next interval", ex.GetType().Name);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
