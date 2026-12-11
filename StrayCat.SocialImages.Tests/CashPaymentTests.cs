using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using StrayCat.Infrastructure.Migrations;
using Microsoft.Extensions.Configuration;
using StrayCat.API.Controllers;
using StrayCat.Application.Common;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;
using Xunit;

[Collection("Trip scheduling database")]
public class CashPaymentTests
{
    [Fact]
    public async Task Cash_confirmation_is_audited_idempotent_and_does_not_change_capacity()
    {
        await using var f = await Fixture.Create();
        var before = await f.Trips.GetTripByIdAsync(f.Trip.Id);
        var first = (await f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id))!;
        Assert.Equal("Confirmed", first.Status); Assert.Equal("Cash", first.PaymentMethod);
        Assert.Equal(f.Owner.Id, first.CashConfirmedByUserId); Assert.NotNull(first.CashConfirmedAt);
        var again = (await f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id))!;
        Assert.Equal(first.CashConfirmedAt, again.CashConfirmedAt);
        Assert.Equal(before!.AvailableDates![0].RemainingGuests, (await f.Trips.GetTripByIdAsync(f.Trip.Id))!.AvailableDates![0].RemainingGuests);
        Assert.False(await f.Service.DeleteBookingAsync(f.Booking.Id));
    }

    [Fact]
    public async Task Live_permission_active_state_and_trip_ownership_are_required_even_for_retries()
    {
        await using var f = await Fixture.Create();
        var other = new Organizer { Name = "Other", Email = "other-" + Guid.NewGuid() + "@example.test", IsActive = true, AcceptCash = true };
        f.Db.Organizers.Add(other); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ConfirmCashAsync(f.Booking.Id, other.Id));
        Assert.False(await f.Service.CanManageBookingAsync(f.Booking.Id, other.Id));
        await f.Db.Organizers.Where(o => o.Id == f.Owner.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.AcceptCash, false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id));
        await f.Db.Organizers.Where(o => o.Id == f.Owner.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.AcceptCash, true).SetProperty(o => o.IsActive, false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id));
        Assert.False(await f.Service.CanManageBookingAsync(f.Booking.Id, f.Owner.Id));
        await f.Db.Organizers.Where(o => o.Id == f.Owner.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.IsActive, true));
        await f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id);
        await f.Db.Organizers.Where(o => o.Id == f.Owner.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.AcceptCash, false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id));
    }

    [Fact]
    public async Task Admin_scope_still_requires_accept_cash()
    {
        await using var f = await Fixture.Create();
        var admin = new Organizer { Name = "Admin", Email = "admin@example.test", IsActive = true };
        f.Db.Organizers.Add(admin); await f.Db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["AdminSettings:AdminEmails:0"] = admin.Email }).Build();
        var service = f.NewService(f.Db, config);
        Assert.True(await service.CanManageBookingAsync(f.Booking.Id, admin.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConfirmCashAsync(f.Booking.Id, admin.Id));
        await f.Db.Organizers.Where(o => o.Id == admin.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.AcceptCash, true));
        Assert.Equal(admin.Id, (await service.ConfirmCashAsync(f.Booking.Id, admin.Id))!.CashConfirmedByUserId);
    }

    [Theory]
    [InlineData("Cancel")]
    [InlineData("Pending")]
    [InlineData("Confirmed")]
    public async Task Non_checkout_states_cannot_be_confirmed_as_cash(string status)
    {
        await using var f = await Fixture.Create();
        await f.Db.Bookings.Where(b => b.Id == f.Booking.Id).ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, status));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id));
        Assert.Null((await f.Service.GetBookingByIdAsync(f.Booking.Id))!.CashConfirmedAt);
    }

    [Fact]
    public async Task Already_paid_checkout_is_reconciled_to_beam_and_cash_is_rejected()
    {
        await using var f = await Fixture.Create(); f.Payment.Verified = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id));
        var stored = (await f.Service.GetBookingByIdAsync(f.Booking.Id))!;
        Assert.Equal("Confirmed", stored.Status); Assert.Equal("Beam", stored.PaymentMethod);
        Assert.Null(stored.CashConfirmedAt);
    }

    [Fact]
    public async Task Provider_outage_does_not_confirm_cash()
    {
        await using var f = await Fixture.Create(); f.Payment.Outage = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id));
        Assert.Equal(BookingStatus.WaitingForPayment, (await f.Service.GetBookingByIdAsync(f.Booking.Id))!.Status);
    }

    [Fact]
    public async Task Late_verified_online_payment_is_flagged_without_replacing_cash_even_after_cancellation()
    {
        await using var f = await Fixture.Create();
        var cash = (await f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id))!;
        cash.Status = BookingStatus.Cancelled;
        await f.Service.UpdateBookingAsync(cash.Id, cash);
        Assert.False(await f.Service.DeleteBookingAsync(cash.Id));
        Assert.False(await f.Service.ConfirmPaymentAsync("link_123", cash.Id, cash.ReferenceCode));
        f.Payment.Verified = true;
        Assert.True(await f.Service.ConfirmPaymentAsync("link_123", cash.Id, cash.ReferenceCode));
        var stored = (await f.Service.GetBookingByIdAsync(cash.Id))!;
        Assert.Equal("Cash", stored.PaymentMethod); Assert.Equal("Cancel", stored.Status);
        Assert.Equal(cash.CashConfirmedAt, stored.CashConfirmedAt); Assert.True(stored.PaymentReviewRequired);
        Assert.Equal("link_123", stored.AdditionalPaymentConfirmationId); Assert.NotNull(stored.AdditionalPaymentReceivedAt);
        Assert.True(await f.Service.ConfirmPaymentAsync("link_123", cash.Id, cash.ReferenceCode));
        Assert.Equal(stored.AdditionalPaymentReceivedAt, (await f.Service.GetBookingByIdAsync(cash.Id))!.AdditionalPaymentReceivedAt);
    }

    [Fact]
    public async Task Competing_cash_and_verified_beam_preserve_both_payment_records()
    {
        await using var f = await Fixture.Create();
        await using var beamDb = f.NewContext();
        var gate = new Payment { Verified = true, Entered = new(), Release = new() };
        var beam = f.NewService(beamDb, payment: gate);
        var settling = beam.ConfirmPaymentAsync("link_123", f.Booking.Id, f.Booking.ReferenceCode);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await f.Service.ConfirmCashAsync(f.Booking.Id, f.Owner.Id);
        gate.Release.SetResult();
        Assert.True(await settling);
        var stored = (await f.Service.GetBookingByIdAsync(f.Booking.Id))!;
        Assert.Equal("Cash", stored.PaymentMethod); Assert.True(stored.PaymentReviewRequired);
        Assert.Equal("link_123", stored.AdditionalPaymentConfirmationId);
    }

    [Fact]
    public async Task Deleting_a_pending_booking_during_provider_verification_does_not_throw()
    {
        await using var f = await Fixture.Create();
        await using var beamDb = f.NewContext();
        var gate = new Payment { Verified = true, Entered = new(), Release = new() };
        var settling = f.NewService(beamDb, payment: gate).ConfirmPaymentAsync("link_123", f.Booking.Id, f.Booking.ReferenceCode);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await f.Service.DeleteBookingAsync(f.Booking.Id));
        gate.Release.SetResult();
        Assert.False(await settling);
    }

    [Fact]
    public async Task Missing_booking_returns_null_and_generic_edits_cannot_settle_payment()
    {
        await using var f = await Fixture.Create();
        Assert.Null(await f.Service.ConfirmCashAsync(int.MaxValue, f.Owner.Id));
        var dto = (await f.Service.GetBookingByIdAsync(f.Booking.Id))!; dto.Status = "Confirmed"; dto.PaymentMethod = "Cash";
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.UpdateBookingAsync(dto.Id, dto));
        Assert.Equal(BookingStatus.WaitingForPayment, (await f.Service.GetBookingByIdAsync(dto.Id))!.Status);
        Assert.True(await f.Service.DeleteBookingAsync(dto.Id));
    }

    [Fact]
    public void Cash_and_generic_mutation_routes_require_authentication()
    {
        foreach (var method in new[] { nameof(BookingsController.ConfirmCash), nameof(BookingsController.UpdateBooking), nameof(BookingsController.DeleteBooking) })
            Assert.NotEmpty(typeof(BookingsController).GetMethod(method)!.GetCustomAttributes(typeof(AuthorizeAttribute), true));
    }

    [Fact]
    public async Task Migration_preserves_existing_bookings_and_defaults_cash_permission_to_false()
    {
        var connection = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use isolated test runner");
        Assert.Contains("straycat_og_tests", connection);
        var schema = "cash_migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var scoped = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema }.ConnectionString;
            await using var db = new StrayCatDbContext(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(scoped).Options);
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE organizers (\"Id\" integer PRIMARY KEY); CREATE TABLE bookings (\"Id\" integer PRIMARY KEY); INSERT INTO organizers VALUES (1); INSERT INTO bookings VALUES (1);");
            var migration = new AddCashPaymentConfirmation(); var generator = db.GetService<IMigrationsSqlGenerator>();
            foreach (var command in generator.Generate(migration.UpOperations, db.Model)) await db.Database.ExecuteSqlRawAsync(command.CommandText);
            Assert.False(await db.Database.SqlQueryRaw<bool>("SELECT \"AcceptCash\" AS \"Value\" FROM organizers WHERE \"Id\" = 1").SingleAsync());
            Assert.False(await db.Database.SqlQueryRaw<bool>("SELECT \"PaymentReviewRequired\" AS \"Value\" FROM bookings WHERE \"Id\" = 1").SingleAsync());
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM bookings WHERE \"PaymentMethod\" IS NULL AND \"CashConfirmedAt\" IS NULL").SingleAsync());
            foreach (var command in generator.Generate(migration.DownOperations, db.Model)) await db.Database.ExecuteSqlRawAsync(command.CommandText);
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM bookings").SingleAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin); await drop.ExecuteNonQueryAsync();
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public StrayCatDbContext Db = null!;
        public Organizer Owner = null!;
        public Trip Trip = null!;
        public Booking Booking = null!;
        public BookingService Service = null!;
        public TripService Trips = null!;
        public Payment Payment = new();
        public static async Task<Fixture> Create()
        {
            var connection = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Run tests/run_blog_social_images.py with an isolated database.");
            Assert.Contains("straycat_og_tests", connection);
            var f = new Fixture { Db = new(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(connection).Options) };
            await f.Db.Database.EnsureCreatedAsync();
            f.Owner = new() { Name = "Cash contributor", Email = Guid.NewGuid() + "@example.test", IsActive = true, AcceptCash = true };
            f.Trip = new() { Title = "Cash test", Organizer = f.Owner, MaxGuests = 2, Price = 100 };
            var date = new TripDate { Trip = f.Trip, StartDate = DateTime.UtcNow.AddDays(3), EndDate = DateTime.UtcNow.AddDays(3).AddHours(2), IsActive = true };
            f.Booking = new() { Trip = f.Trip, TripDate = date, ReferenceCode = new ReferenceCodeGenerator().GenerateReferenceCode(), CustomerName = "Customer", CustomerEmail = "guest@example.test", GuestCount = 1, TotalPrice = 100, GrandTotal = 100, Status = BookingStatus.WaitingForPayment, PaymentIntentClientSecret = "https://pay.beamcheckout.com/merchant/link_123", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            f.Db.Bookings.Add(f.Booking); await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
            f.Service = f.NewService(f.Db); f.Trips = new(f.Db);
            return f;
        }
        public StrayCatDbContext NewContext() => new(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(Db.Database.GetConnectionString()).Options);
        public BookingService NewService(StrayCatDbContext db, IConfiguration? config = null, Payment? payment = null) => new(db, new ReferenceCodeGenerator(), config ?? new ConfigurationBuilder().Build(), payment ?? Payment, null!);
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
    private sealed class Payment : IPaymentService
    {
        public bool Verified, Outage;
        public TaskCompletionSource? Entered, Release;
        public async Task<bool> VerifyPaymentAsync(string id, string reference, decimal amount, string url)
        {
            if (Outage) throw new HttpRequestException("Provider unavailable");
            Assert.Equal("link_123", id); Assert.Equal(100, amount);
            Entered?.SetResult(); if (Release != null) await Release.Task;
            return Verified;
        }
        public Task<string> CreatePaymentUrl(string name, int id, string reference, decimal amount, decimal unitPrice, int quantity, string image) => throw new NotSupportedException();
        public Task<string> CreatePaymentIntentAsync(decimal amount, string currency = "thb") => throw new NotSupportedException();
        public Task<bool> ConfirmPaymentAsync(string id, int booking, string reference) => throw new NotSupportedException();
    }
}
