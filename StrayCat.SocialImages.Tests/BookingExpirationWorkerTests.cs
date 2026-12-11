using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StrayCat.API.Controllers;
using StrayCat.API.Workers;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Settings;
using Xunit;

public class BookingExpirationWorkerTests
{
    [Fact]
    public void Defaults_and_invalid_configuration_are_explicit()
    {
        var settings = new BookingPaymentSettings();
        Assert.True(settings.IsValid()); Assert.True(settings.WorkerEnabled);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.SweepInterval);
        Assert.Equal(TimeSpan.FromDays(1), settings.PaymentWindow);
        settings.SweepInterval = TimeSpan.Zero; Assert.False(settings.IsValid());
        settings.SweepInterval = TimeSpan.FromMinutes(5);
        settings.BatchSize = 0; Assert.False(settings.IsValid());
        settings.BatchSize = 100; settings.PaymentWindow = TimeSpan.FromSeconds(-1); Assert.False(settings.IsValid());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Disabled_worker_does_not_resolve_or_run_cleanup(bool expiration, bool worker)
    {
        var state = new State();
        await using var provider = Services(state);
        using var hosted = Worker(provider, new() { ExpirationEnabled = expiration, WorkerEnabled = worker }, new Clock());
        await hosted.StartAsync(CancellationToken.None);
        // ExecuteTask completes immediately when disabled; no timing-based assertion is needed.
        await hosted.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, state.Calls);
        await hosted.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Worker_runs_on_startup_uses_configured_interval_and_recovers_with_fresh_disposed_scopes()
    {
        var state = new State { FailFirst = true };
        await using var provider = Services(state);
        var clock = new Clock();
        using var hosted = Worker(provider, new() { SweepInterval = TimeSpan.FromMinutes(7) }, clock);
        await hosted.StartAsync(CancellationToken.None);
        var first = await state.Disposed.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, state.Calls);
        Assert.Equal(TimeSpan.FromMinutes(7), clock.Period);
        clock.Fire();
        var second = await state.Disposed.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, state.Calls); Assert.NotEqual(first, second);
        await hosted.StopAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData(null, 401)]
    [InlineData("wrong", 401)]
    [InlineData("manual-test-secret", 200)]
    public async Task Manual_endpoint_requires_secret_and_prevents_caching(string? token, int status)
    {
        var service = new Trigger();
        var controller = Controller(service, "manual-test-secret", token);
        var result = await controller.Run(CancellationToken.None);
        if (status == 401) Assert.IsType<UnauthorizedResult>(result);
        else Assert.IsType<OkObjectResult>(result);
        Assert.Equal(status == 200 ? 1 : 0, service.Calls);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl);
    }

    private static BookingExpirationController Controller(Trigger service, string secret, string? token)
    {
        var controller = new BookingExpirationController(service, Options.Create(new BookingPaymentSettings { WorkerEnabled = false, ManualTriggerToken = secret }), NullLogger<BookingExpirationController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        if (token != null) controller.Request.Headers["X-Cron-Token"] = token;
        return controller;
    }

    [Fact]
    public async Task Unconfigured_token_disables_only_manual_trigger_and_failures_return_retryable_status()
    {
        var service = new Trigger();
        var controller = Controller(service, "", "anything");
        Assert.Equal(503, Assert.IsType<ObjectResult>(await controller.Run(CancellationToken.None)).StatusCode);
        Assert.Equal(0, service.Calls);
        controller = Controller(service, "manual-test-secret", "manual-test-secret");
        service.Result.Failed = 1;
        Assert.Equal(503, Assert.IsType<ObjectResult>(await controller.Run(CancellationToken.None)).StatusCode);
        service.Result.Failed = 0; service.Result.AlreadyRunning = true;
        Assert.True(Assert.IsType<BookingExpirationResult>(Assert.IsType<OkObjectResult>(await controller.Run(CancellationToken.None)).Value).AlreadyRunning);
    }

    private static ServiceProvider Services(State state) => new ServiceCollection().AddSingleton(state)
        .AddScoped<IBookingExpirationService, ScopedCleanup>().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    private static BookingExpirationWorker Worker(IServiceProvider provider, BookingPaymentSettings settings, TimeProvider clock)
        => new(provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(settings), clock, NullLogger<BookingExpirationWorker>.Instance);
    private sealed class State
    {
        public int Calls;
        public bool FailFirst;
        public Channel<Guid> Disposed = Channel.CreateUnbounded<Guid>();
    }
    private sealed class ScopedCleanup(State state) : IBookingExpirationService, IAsyncDisposable
    {
        private readonly Guid id = Guid.NewGuid();
        public Task<BookingExpirationResult> RunAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref state.Calls) == 1 && state.FailFirst) throw new HttpRequestException("test outage");
            return Task.FromResult(new BookingExpirationResult());
        }
        public ValueTask DisposeAsync() { state.Disposed.Writer.TryWrite(id); return ValueTask.CompletedTask; }
    }
    private sealed class Trigger : IBookingExpirationService
    {
        public int Calls;
        public BookingExpirationResult Result = new();
        public Task<BookingExpirationResult> RunAsync(CancellationToken cancellationToken = default)
        { Calls++; return Task.FromResult(Result); }
    }
    private sealed class Clock : TimeProvider
    {
        private TimerCallback? callback;
        private object? callbackState;
        public TimeSpan Period;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        { this.callback = callback; callbackState = state; Period = period; return new Timer(); }
        public void Fire() => callback!(callbackState);
        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
