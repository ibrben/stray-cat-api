using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using StrayCat.API.Controllers;
using StrayCat.Application.Common;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using StrayCat.Application.Settings;
using StrayCat.Domain.Entities;
using StrayCat.Domain.Enums;
using StrayCat.Infrastructure.Data;
using StrayCat.Infrastructure.Migrations;
using Xunit;

[Collection("Trip scheduling database")]
public class BookingExpirationTests
{
    [Fact]
    public async Task Migration_preserves_history_adds_index_and_matches_model()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking;
        var migration = new AddBookingPaymentExpiration();
        var generator = f.Db.GetService<IMigrationsSqlGenerator>();
        foreach (var command in generator.Generate(migration.DownOperations, f.Db.Model))
            await f.Db.Database.ExecuteSqlRawAsync(command.CommandText);
        foreach (var command in generator.Generate(migration.UpOperations, f.Db.Model))
            await f.Db.Database.ExecuteSqlRawAsync(command.CommandText);
        var preserved = await f.Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id);
        Assert.Equal(booking.Status, preserved.Status);
        Assert.Equal(booking.GuestCount, preserved.GuestCount);
        Assert.Null(preserved.PaymentDueAt); Assert.Null(preserved.CancelledAt);
        Assert.Equal(1, await f.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_indexes WHERE schemaname = current_schema() AND indexname = 'IX_bookings_PaymentDueAt_Id'").SingleAsync());
        Assert.False(f.Db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Backfill_assigns_one_fresh_window_only_to_eligible_legacy_bookings_and_is_idempotent()
    {
        await using var f = await Fixture.Create();
        var legacy = (await f.Book()).Booking;
        var paid = (await f.Book(f.SecondDate.Id)).Booking;
        await f.Db.Bookings.Where(b => b.Id == legacy.Id || b.Id == paid.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.PaymentDueAt, (DateTime?)null));
        await f.Db.Bookings.Where(b => b.Id == paid.Id).ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, BookingStatus.Confirmed));
        Assert.Equal(1, await BookingDeadlineBackfill.RunAsync(f.Db, f.Settings, f.Time));
        var expected = f.Time.Now.AddDays(1).UtcDateTime;
        Assert.Equal(expected, (await f.Bookings.GetBookingByIdAsync(legacy.Id))!.PaymentDueAt);
        Assert.Null((await f.Bookings.GetBookingByIdAsync(paid.Id))!.PaymentDueAt);
        f.Time.Now = f.Time.Now.AddDays(1);
        Assert.Equal(0, await BookingDeadlineBackfill.RunAsync(f.Db, f.Settings, f.Time));
        Assert.Equal(expected, (await f.Bookings.GetBookingByIdAsync(legacy.Id))!.PaymentDueAt);
    }

    [Fact]
    public async Task Default_deadline_is_24_hours_and_custom_window_is_persisted_and_sent_to_provider()
    {
        await using var f = await Fixture.Create();
        var first = await f.Book();
        Assert.Equal(f.Time.Now.UtcDateTime.AddDays(1), first.Booking.PaymentDueAt);
        Assert.Equal(first.Booking.PaymentDueAt, f.Payment.Deadline);
        Assert.Equal(f.Time.Now.UtcDateTime, first.Booking.CreatedAt);
        f.Settings.PaymentWindow = TimeSpan.FromHours(2);
        var second = await f.Book(f.SecondDate.Id);
        Assert.Equal(f.Time.Now.UtcDateTime.AddHours(2), second.Booking.PaymentDueAt);
        Assert.Equal(first.Booking.PaymentDueAt, (await f.Bookings.GetBookingByIdAsync(first.Booking.Id))!.PaymentDueAt);
        var edit = (await f.Bookings.GetBookingByIdAsync(first.Booking.Id))!;
        edit.PaymentDueAt = f.Time.Now.AddYears(1).UtcDateTime;
        edit.CancellationReason = "injected";
        await f.Bookings.UpdateBookingAsync(edit.Id, edit);
        var saved = (await f.Bookings.GetBookingByIdAsync(edit.Id))!;
        Assert.Equal(first.Booking.PaymentDueAt, saved.PaymentDueAt);
        Assert.Null(saved.CancellationReason);
    }

    [Fact]
    public async Task At_deadline_cleanup_releases_exact_session_capacity_and_is_idempotent()
    {
        await using var f = await Fixture.Create();
        var first = (await f.Book(guests: 2)).Booking;
        var second = (await f.Book(f.SecondDate.Id)).Booking;
        f.Time.Now = f.Time.Now.AddDays(1).AddTicks(-1);
        Assert.Equal(0, (await f.Cleaner().RunAsync()).Checked);
        f.Time.Now = f.Time.Now.AddTicks(1);
        // Keep the second date's reservation current.
        await f.Db.Bookings.Where(b => b.Id == second.Id).ExecuteUpdateAsync(u => u.SetProperty(b => b.PaymentDueAt, f.Time.Now.AddHours(1).UtcDateTime));
        var result = await f.Cleaner().RunAsync();
        Assert.Equal(1, result.Cancelled);
        var cancelled = (await f.Bookings.GetBookingByIdAsync(first.Id))!;
        Assert.Equal(BookingStatus.Cancelled, cancelled.Status);
        Assert.Equal("PaymentTimeout", cancelled.CancellationReason);
        Assert.Equal(f.Time.Now.UtcDateTime, cancelled.CancelledAt);
        Assert.False(await f.Bookings.DeleteBookingAsync(first.Id));
        var trip = (await new TripService(f.Db).GetTripByIdAsync(f.Trip.Id))!;
        Assert.Equal(2, trip.AvailableDates!.Single(d => d.TripDateId == f.FirstDate.Id).RemainingGuests);
        Assert.Equal(1, trip.AvailableDates!.Single(d => d.TripDateId == f.SecondDate.Id).RemainingGuests);
        Assert.Equal(0, (await f.Cleaner().RunAsync()).Checked);
        f.Db.ChangeTracker.Clear();
        Assert.Equal(2, (await f.Book(guests: 2)).Booking.GuestCount);
    }

    [Theory]
    [InlineData("Pending", null, false)]
    [InlineData("Confirmed", "Beam", false)]
    [InlineData("Confirmed", "Cash", false)]
    [InlineData("Cancel", null, false)]
    [InlineData("Waiting for Payment", null, true)]
    public async Task Cleanup_preserves_other_states_and_payment_review(string status, string? method, bool review)
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking;
        await f.Db.Bookings.Where(b => b.Id == booking.Id).ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, status)
            .SetProperty(b => b.PaymentMethod, method).SetProperty(b => b.PaymentReviewRequired, review));
        f.Time.Now = f.Time.Now.AddDays(2);
        Assert.Equal(0, (await f.Cleaner().RunAsync()).Checked);
        Assert.Equal(status, (await f.Bookings.GetBookingByIdAsync(booking.Id))!.Status);
    }

    [Fact]
    public async Task Verified_payment_with_delayed_webhook_is_confirmed_instead_of_cancelled()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking;
        f.Time.Now = f.Time.Now.AddDays(2);
        f.Payment.State = PaymentVerification.Paid;
        var result = await f.Cleaner().RunAsync();
        Assert.Equal(1, result.Confirmed);
        Assert.Equal(0, result.Cancelled);
        Assert.Equal(BookingStatus.Confirmed, (await f.Bookings.GetBookingByIdAsync(booking.Id))!.Status);
    }

    [Fact]
    public async Task Payment_after_seat_release_is_recorded_once_without_restoring_booking()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking;
        f.Time.Now = f.Time.Now.AddDays(2);
        Assert.Equal(1, (await f.Cleaner().RunAsync()).Cancelled);
        f.Payment.State = PaymentVerification.Paid;
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        var first = (await f.Bookings.GetBookingByIdAsync(booking.Id))!;
        f.Time.Now = f.Time.Now.AddMinutes(1);
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        var again = (await f.Bookings.GetBookingByIdAsync(booking.Id))!;
        Assert.Equal(BookingStatus.Cancelled, again.Status);
        Assert.True(again.PaymentReviewRequired);
        Assert.Equal("link_123", again.LatePaymentConfirmationId);
        Assert.Equal(first.LatePaymentReceivedAt, again.LatePaymentReceivedAt);
        Assert.Null(again.AdditionalPaymentConfirmationId);
        Assert.Null(again.PaymentMethod);
        Assert.False(await f.Bookings.DeleteBookingAsync(booking.Id));
    }

    [Fact]
    public async Task Original_paid_webhook_replay_after_manual_cancellation_does_not_create_a_late_receipt()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking;
        f.Payment.State = PaymentVerification.Paid;
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        var paid = (await f.Bookings.GetBookingByIdAsync(booking.Id))!;
        paid.Status = BookingStatus.Cancelled;
        await f.Bookings.UpdateBookingAsync(paid.Id, paid);
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        var cancelled = (await f.Bookings.GetBookingByIdAsync(booking.Id))!;
        Assert.Equal(BookingStatus.Cancelled, cancelled.Status);
        Assert.Equal("Manual", cancelled.CancellationReason);
        Assert.False(cancelled.PaymentReviewRequired);
        Assert.Null(cancelled.LatePaymentConfirmationId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_or_failed_provider_checks_retain_seats_back_off_and_do_not_starve_other_bookings(bool outage)
    {
        await using var f = await Fixture.Create();
        var first = (await f.Book()).Booking;
        var second = (await f.Book(f.SecondDate.Id)).Booking;
        f.Time.Now = f.Time.Now.AddDays(2);
        f.Settings.BatchSize = 1;
        f.Payment.State = PaymentVerification.Unknown;
        f.Payment.Outage = outage;
        var result = await f.Cleaner().RunAsync();
        Assert.Equal(1, result.Deferred);
        Assert.Equal(outage ? 1 : 0, result.Failed);
        var next = await f.Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == first.Id);
        Assert.Equal(BookingStatus.WaitingForPayment, next.Status);
        Assert.Equal(f.Time.Now.Add(f.Settings.RetryDelay).UtcDateTime, next.ExpirationNextAttemptAt);
        f.Payment.Outage = false;
        f.Payment.State = PaymentVerification.Unpaid;
        Assert.Equal(1, (await f.Cleaner().RunAsync()).Cancelled);
        Assert.Equal(BookingStatus.Cancelled, (await f.Bookings.GetBookingByIdAsync(second.Id))!.Status);
        Assert.Equal(0, (await f.Cleaner().RunAsync()).Checked);
        f.Time.Now = f.Time.Now.Add(f.Settings.RetryDelay);
        Assert.Equal(1, (await f.Cleaner().RunAsync()).Cancelled);
    }

    [Fact]
    public async Task Manual_cleanup_works_with_worker_disabled_and_global_disable_prevents_all_sweeps()
    {
        await using var f = await Fixture.Create();
        await f.Book(); f.Time.Now = f.Time.Now.AddDays(2);
        f.Settings.WorkerEnabled = false;
        f.Settings.ExpirationEnabled = false;
        Assert.True((await f.Cleaner().RunAsync()).Disabled);
        f.Settings.ExpirationEnabled = true;
        Assert.Equal(1, (await f.Cleaner().RunAsync()).Cancelled);
    }

    [Fact]
    public async Task Concurrent_manual_sweep_skips_running_sweep_and_lock_is_released()
    {
        await using var f = await Fixture.Create();
        await f.Book(); f.Time.Now = f.Time.Now.AddDays(2);
        f.Payment.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Payment.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = f.Cleaner().RunAsync();
        await f.Payment.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await using var other = f.NewContext();
        try { Assert.True((await f.Cleaner(other).RunAsync()).AlreadyRunning); }
        finally { f.Payment.Release.TrySetResult(); }
        Assert.Equal(1, (await running).Cancelled);
        Assert.False((await f.Cleaner(other).RunAsync()).AlreadyRunning);
    }

    [Fact]
    public async Task Cash_confirmation_winning_during_cleanup_verification_is_never_cancelled()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking;
        // Cleaner sees overdue time; cash confirms just before the deadline using its own clock/context.
        f.Time.Now = f.Time.Now.AddDays(2);
        f.Payment.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Payment.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = f.Cleaner().RunAsync();
        await f.Payment.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await using var cashDb = f.NewContext();
        var cashTime = new Clock { Now = f.Time.Now.AddDays(-2) };
        var cash = f.NewBookings(cashDb, new Payment(), cashTime);
        try { await cash.ConfirmCashAsync(booking.Id, f.Owner.Id); }
        finally { f.Payment.Release.TrySetResult(); }
        Assert.Equal(0, (await running).Cancelled);
        Assert.Equal("Cash", (await f.Bookings.GetBookingByIdAsync(booking.Id))!.PaymentMethod);
    }

    [Fact]
    public async Task Overdue_unpaid_booking_cannot_be_confirmed_as_cash()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking; f.Time.Now = f.Time.Now.AddDays(2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Bookings.ConfirmCashAsync(booking.Id, f.Owner.Id));
        var stored = (await f.Bookings.GetBookingByIdAsync(booking.Id))!;
        Assert.Equal(BookingStatus.Cancelled, stored.Status);
        Assert.Equal("PaymentTimeout", stored.CancellationReason);
        Assert.Null(stored.CashConfirmedAt);
    }

    [Fact]
    public async Task Cancellation_releases_sweep_lock_and_next_run_can_continue()
    {
        await using var f = await Fixture.Create();
        await f.Book(); f.Time.Now = f.Time.Now.AddDays(2);
        f.Payment.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Payment.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var running = f.Cleaner().RunAsync(cancel.Token);
        await f.Payment.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        f.Payment.Release.TrySetResult(); f.Payment.Entered = null; f.Payment.Release = null;
        f.Time.Now = f.Time.Now.Add(f.Settings.RetryDelay);
        await using var other = f.NewContext();
        var next = await f.Cleaner(other).RunAsync();
        Assert.False(next.AlreadyRunning); Assert.Equal(1, next.Cancelled);
    }

    [Fact]
    public async Task Online_confirmation_winning_during_cleanup_verification_keeps_its_seats()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking; f.Time.Now = f.Time.Now.AddDays(2);
        f.Payment.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Payment.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = f.Cleaner().RunAsync();
        await f.Payment.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await using var onlineDb = f.NewContext();
        try
        {
            var online = f.NewBookings(onlineDb, new Payment { State = PaymentVerification.Paid });
            Assert.True(await online.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        }
        finally { f.Payment.Release.TrySetResult(); }
        Assert.Equal(0, (await running).Cancelled);
        Assert.Equal(BookingStatus.Confirmed, (await f.Bookings.GetBookingByIdAsync(booking.Id))!.Status);
    }

    [Fact]
    public async Task Budget_expiry_defers_work_and_releases_lock_for_next_sweep()
    {
        await using var f = await Fixture.Create();
        var booking = (await f.Book()).Booking; f.Time.Now = f.Time.Now.AddDays(2);
        f.Settings.MaxRunDuration = TimeSpan.FromMilliseconds(250);
        f.Payment.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = await f.Cleaner().RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.BudgetExhausted);
        Assert.Equal(BookingStatus.WaitingForPayment, (await f.Bookings.GetBookingByIdAsync(booking.Id))!.Status);
        f.Settings.MaxRunDuration = TimeSpan.FromSeconds(30);
        f.Payment.Release.TrySetResult();
        f.Time.Now = f.Time.Now.Add(f.Settings.RetryDelay);
        await using var other = f.NewContext();
        Assert.Equal(1, (await f.Cleaner(other).RunAsync()).Cancelled);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private string schema = "";
        private string connection = "";
        public StrayCatDbContext Db = null!;
        public Clock Time = new();
        public BookingPaymentSettings Settings = new();
        public Payment Payment = new();
        public BookingService Bookings = null!;
        public Trip Trip = null!;
        public Organizer Owner = null!;
        public TripDate FirstDate = null!, SecondDate = null!;
        public static async Task<Fixture> Create()
        {
            var original = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use tests/run_blog_social_images.py");
            Assert.Contains("straycat_og_tests", original);
            var f = new Fixture { schema = "expiration_" + Guid.NewGuid().ToString("N") };
            await using var admin = new NpgsqlConnection(original); await admin.OpenAsync();
            await using (var create = new NpgsqlCommand($"CREATE SCHEMA {f.schema}", admin)) await create.ExecuteNonQueryAsync();
            f.connection = new NpgsqlConnectionStringBuilder(original) { SearchPath = f.schema }.ConnectionString;
            f.Db = f.NewContext();
            await f.Db.Database.ExecuteSqlRawAsync(f.Db.Database.GenerateCreateScript());
            f.Owner = new() { Name = "Owner", Email = Guid.NewGuid() + "@example.test", AcceptCash = true, IsActive = true };
            f.Trip = new() { Title = "Expiration test", Organizer = f.Owner, MaxGuests = 2, Price = 100, ScheduleMode = TripScheduleMode.ChooseDate };
            foreach (var code in CheckoutPaymentMethods.Online) f.Trip.PaymentMethods.Add(new() { PaymentMethodCode = code });
            f.FirstDate = new() { Trip = f.Trip, IsActive = true, StartDate = DateTime.UtcNow.AddDays(30), EndDate = DateTime.UtcNow.AddDays(31) };
            f.SecondDate = new() { Trip = f.Trip, IsActive = true, StartDate = DateTime.UtcNow.AddDays(40), EndDate = DateTime.UtcNow.AddDays(41) };
            f.Db.TripDates.AddRange(f.FirstDate, f.SecondDate); await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
            f.Bookings = f.NewBookings(f.Db);
            return f;
        }
        public StrayCatDbContext NewContext() => new(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(connection).Options);
        public BookingService NewBookings(StrayCatDbContext db, Payment? payment = null, Clock? time = null)
            => new(db, new ReferenceCodeGenerator(), new ConfigurationBuilder().Build(), payment ?? Payment, null!, time ?? Time, Options.Create(Settings));
        public BookingExpirationService Cleaner(StrayCatDbContext? db = null)
            => new(db ?? Db, db == null ? Bookings : NewBookings(db), Options.Create(Settings), Time, NullLogger<BookingExpirationService>.Instance);
        public Task<CreateBookingResponse> Book(int? date = null, int guests = 1)
            => Bookings.CreateBookingAsync(new() { TripId = Trip.Id, TripDateId = date ?? FirstDate.Id, GuestCount = guests, TotalPrice = 100 * guests, CustomerName = "Customer", CustomerEmail = "customer@example.test" });
        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await using var db = new NpgsqlConnection(connection); await db.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", db); await drop.ExecuteNonQueryAsync();
        }
    }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(DateTime.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Payment : IPaymentService
    {
        public Task<string> CreateCheckoutAsync(string name, int id, string reference, decimal amount, decimal price, int quantity,
            string image, DateTime? deadline, IReadOnlyCollection<string> methods, CancellationToken ct = default)
            => CreatePaymentUrlWithDeadlineAsync(name, id, reference, amount, price, quantity, image, deadline);
        public PaymentVerification State = PaymentVerification.Unpaid;
        public bool Outage;
        public DateTime? Deadline;
        public TaskCompletionSource? Entered, Release;
        public async Task<PaymentVerification> GetPaymentStateAsync(string id, string reference, decimal amount, string url, CancellationToken cancellationToken = default)
        {
            Entered?.TrySetResult();
            if (Release != null) await Release.Task.WaitAsync(cancellationToken);
            if (Outage) throw new HttpRequestException("Provider unavailable");
            return State;
        }
        public Task<bool> VerifyPaymentAsync(string id, string reference, decimal amount, string url) => Task.FromResult(State == PaymentVerification.Paid);
        public Task<string> CreatePaymentUrlWithDeadlineAsync(string name, int id, string reference, decimal amount, decimal price, int quantity, string image, DateTime? deadline)
        { Deadline = deadline; return Task.FromResult("https://pay.beamcheckout.com/merchant/link_123"); }
        public Task<string> CreatePaymentUrl(string name, int id, string reference, decimal amount, decimal price, int quantity, string image) => throw new NotSupportedException();
        public Task<string> CreatePaymentIntentAsync(decimal amount, string currency = "thb") => throw new NotSupportedException();
        public Task<bool> ConfirmPaymentAsync(string id, int booking, string reference) => throw new NotSupportedException();
    }
}
