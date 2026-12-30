using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;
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
public class PromotionTests
{
    [Fact]
    public async Task Unbooked_trip_can_be_deleted_with_assignments_and_method_rows_without_deleting_promotion()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        Assert.True(await f.Trips.DeleteTripAsync(f.Trip.TripId, f.Owner));
        Assert.False(await f.Db.TripPaymentMethods.AnyAsync());
        Assert.False(await f.Db.TripPromotions.AnyAsync());
        Assert.True(await f.Db.Promotions.AnyAsync(x => x.Id == p.Id));
    }

    [Fact]
    public async Task Database_requires_promotion_snapshot_and_blocks_schema_downgrade_after_use()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        var b = (await f.Book(p.Id, CheckoutPaymentMethods.MobileBanking, 950)).Booking;
        var constraint = await Assert.ThrowsAsync<PostgresException>(() => f.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE bookings SET \"CurrencyCode\" = NULL WHERE \"Id\" = {b.Id}"));
        Assert.Equal("CK_bookings_promotion", constraint.ConstraintName);
        var migration = new AddPromotionsAndTripPaymentMethods();
        var guard = f.Db.GetService<IMigrationsSqlGenerator>().Generate(migration.DownOperations, f.Db.Model)[0];
        var blocked = await Assert.ThrowsAsync<PostgresException>(() => f.Db.Database.ExecuteSqlRawAsync(guard.CommandText));
        Assert.Contains("Cannot remove promotion schema", blocked.MessageText);
        Assert.Equal(950, (await f.Bookings.GetBookingByIdAsync(b.Id))!.GrandTotal);
    }

    [Fact]
    public async Task Later_bank_promotion_is_optional_and_full_price_card_checkout_remains_available()
    {
        await using var f = await Fixture.Create();
        var before = await f.Book(null, CheckoutPaymentMethods.Card);
        f.Time.Now = f.Time.Now.AddDays(2);
        var promotion = await f.Promote();
        var offers = await f.Promotions.OffersAsync(f.Trip.TripId, null, 1, default);
        var offer = Assert.Single(offers);
        Assert.Equal(950, offer.Quote.GrandTotal);
        Assert.Equal(new[] { CheckoutPaymentMethods.MobileBanking }, offer.Quote.AvailablePaymentMethodCodes);
        var normal = await f.Pricing.QuoteAsync(f.Request());
        Assert.Contains(CheckoutPaymentMethods.Card, normal.AvailablePaymentMethodCodes);
        Assert.Equal(1000, normal.GrandTotal);
        var discounted = await f.Book(promotion.Id, CheckoutPaymentMethods.MobileBanking, 950);
        Assert.Equal(50, discounted.Booking.DiscountAmount);
        Assert.Equal(promotion.Id, discounted.Booking.PromotionId);
        Assert.Equal(950, f.Payment.Amount);
        Assert.Equal(new[] { CheckoutPaymentMethods.MobileBanking }, f.Payment.Methods);
        var card = await f.Book(null, CheckoutPaymentMethods.Card, 1000);
        Assert.Null(card.Booking.PromotionId);
        Assert.Equal(0, card.Booking.DiscountAmount);
        Assert.Equal(1000, card.Booking.GrandTotal);
        Assert.Equal(1000, (await f.Bookings.GetBookingByIdAsync(before.Booking.Id))!.GrandTotal);
        Assert.Equal(1000, (await f.Trips.GetTripByIdAsync(f.Trip.TripId))!.Price);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(promotion.Id, CheckoutPaymentMethods.Card));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(promotion.Id, null));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(promotion.Id, CheckoutPaymentMethods.MobileBanking));
    }

    [Fact]
    public async Task Multiple_promotion_methods_are_intersected_with_trip_settings_and_global_availability()
    {
        await using var f = await Fixture.Create();
        var promotion = await f.Promote(CheckoutPaymentMethods.Card, CheckoutPaymentMethods.MobileBanking, CheckoutPaymentMethods.EWallets);
        await f.Promotions.SetTripMethodsAsync(f.Trip.TripId, [CheckoutPaymentMethods.Card, CheckoutPaymentMethods.MobileBanking], f.Owner, default);
        var quote = await f.Pricing.QuoteAsync(f.Request(promotion.Id));
        Assert.Equal(new[] { CheckoutPaymentMethods.Card, CheckoutPaymentMethods.MobileBanking }, quote.AvailablePaymentMethodCodes);
        f.Config["Payment:AllowedMethods:Card"] = "false";
        quote = await f.Pricing.QuoteAsync(f.Request(promotion.Id));
        Assert.Equal(new[] { CheckoutPaymentMethods.MobileBanking }, quote.AvailablePaymentMethodCodes);
        await f.Promotions.SetTripMethodsAsync(f.Trip.TripId, [CheckoutPaymentMethods.QrPromptPay], f.Owner, default);
        Assert.Empty(await f.Promotions.OffersAsync(f.Trip.TripId, null, 1, default));
        Assert.Equal(1000, (await f.Pricing.QuoteAsync(f.Request())).GrandTotal);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Pricing.QuoteAsync(f.Request(promotion.Id)));
    }

    [Fact]
    public async Task Promotion_edits_detachment_and_generic_booking_edits_preserve_checkout_snapshots()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        var booked = (await f.Book(p.Id, CheckoutPaymentMethods.MobileBanking, 950)).Booking;
        p.Name = "Updated"; p.DiscountValue = 10;
        await f.Promotions.SaveAsync(p.Id, p, f.Owner, default);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(p.Id, CheckoutPaymentMethods.MobileBanking, 950));
        await f.Promotions.AssignAsync(f.Trip.TripId, p.Id, f.Owner, true, default);
        booked.Notes = "Edited contact notes"; booked.DiscountAmount = 999; booked.CheckoutPaymentMethodCode = CheckoutPaymentMethods.Card;
        Assert.True(await f.Bookings.UpdateBookingAsync(booked.Id, booked));
        f.Db.ChangeTracker.Clear();
        var stored = (await f.Bookings.GetBookingByIdAsync(booked.Id))!;
        Assert.Equal(950, stored.GrandTotal);
        Assert.Equal(50, stored.DiscountAmount);
        Assert.Equal(5, stored.PromotionDiscountValue);
        Assert.Equal("Bank offer", stored.PromotionName);
        Assert.Equal(CheckoutPaymentMethods.MobileBanking, stored.CheckoutPaymentMethodCode);
        Assert.False(await f.Bookings.DeleteBookingAsync(stored.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.DeleteTripAsync(f.Trip.TripId, f.Owner));
        Assert.Empty(await f.Promotions.OffersAsync(f.Trip.TripId, null, 1, default));
    }

    [Fact]
    public async Task Promotion_and_trip_management_enforce_live_ownership_and_admin_scope()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        var outsider = new Organizer { Name = "Other", Email = "other@example.test", IsActive = true };
        f.Db.Organizers.Add(outsider); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Promotions.GetAsync(p.Id, outsider.Id, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Promotions.SetTripMethodsAsync(f.Trip.TripId, [CheckoutPaymentMethods.Card], outsider.Id, default));
        var otherTrip = await f.Trips.CreateTripAsync(f.NewTrip(), outsider.Id);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Promotions.AssignAsync(otherTrip.TripId, p.Id, outsider.Id, false, default));
        f.Config["AdminSettings:AdminEmails:0"] = outsider.Email;
        Assert.Equal(p.Id, (await f.Promotions.GetAsync(p.Id, outsider.Id, default)).Id);
        await f.Promotions.ArchiveAsync(p.Id, outsider.Id, default);
        Assert.Empty(await f.Promotions.OffersAsync(f.Trip.TripId, null, 1, default));
        await f.Db.Organizers.Where(o => o.Id == outsider.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.IsActive, false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Promotions.ListAsync(outsider.Id, default));
    }

    [Fact]
    public async Task Eligibility_enforces_windows_minimums_caps_and_positive_payable_totals()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        p.MinimumSubtotal = 2000;
        await f.Promotions.SaveAsync(p.Id, p, f.Owner, default);
        Assert.Empty(await f.Promotions.OffersAsync(f.Trip.TripId, null, 1, default));
        var request = f.Request(p.Id); request.GuestCount = 2;
        Assert.Equal(100, (await f.Pricing.QuoteAsync(request)).DiscountAmount);
        p.MinimumSubtotal = 0; p.DiscountValue = 25; p.MaximumDiscountAmount = 75;
        p.StartsAt = f.Time.Now.UtcDateTime; p.EndsAt = f.Time.Now.AddHours(1).UtcDateTime;
        await f.Promotions.SaveAsync(p.Id, p, f.Owner, default);
        Assert.Equal(75, (await f.Pricing.QuoteAsync(f.Request(p.Id))).DiscountAmount);
        f.Time.Now = f.Time.Now.AddHours(1);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Pricing.QuoteAsync(f.Request(p.Id)));
        p.StartsAt = f.Time.Now.AddHours(1).UtcDateTime; p.EndsAt = null;
        await f.Promotions.SaveAsync(p.Id, p, f.Owner, default);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Pricing.QuoteAsync(f.Request(p.Id)));
        p.StartsAt = f.Time.Now.AddHours(-1).UtcDateTime; p.DiscountValue = 100; p.MaximumDiscountAmount = null;
        await f.Promotions.SaveAsync(p.Id, p, f.Owner, default);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Pricing.QuoteAsync(f.Request(p.Id)));
    }

    [Theory]
    [InlineData(101, "Percentage", 5, null, 5.05)]
    [InlineData(101, "Percentage", 0.5, null, 0.51)]
    [InlineData(1000, "Percentage", 10, 30.0, 30)]
    [InlineData(1000, "FixedAmount", 55.25, null, 55.25)]
    [InlineData(100, "FixedAmount", 200, null, 100)]
    public void Discounts_use_decimal_booking_level_rounding_and_caps(double subtotal, string type, double value, double? cap, double expected)
        => Assert.Equal((decimal)expected, CheckoutPricingService.CalculateDiscount((decimal)subtotal, type, (decimal)value, cap.HasValue ? (decimal)cap : null));

    [Fact]
    public async Task Invalid_terms_and_method_lists_are_rejected_before_writing()
    {
        await using var f = await Fixture.Create();
        var input = f.Terms(); input.PaymentMethodCodes = [];
        await Assert.ThrowsAsync<ArgumentException>(() => f.Promotions.SaveAsync(null, input, f.Owner, default));
        input = f.Terms(); input.PaymentMethodCodes = ["BankTransfer"];
        await Assert.ThrowsAsync<ArgumentException>(() => f.Promotions.SaveAsync(null, input, f.Owner, default));
        input = f.Terms(); input.DiscountValue = 101;
        await Assert.ThrowsAsync<ArgumentException>(() => f.Promotions.SaveAsync(null, input, f.Owner, default));
        input = f.Terms(); input.DiscountValue = 5.555m;
        await Assert.ThrowsAsync<ArgumentException>(() => f.Promotions.SaveAsync(null, input, f.Owner, default));
        input = f.Terms(); input.StartsAt = DateTime.SpecifyKind(input.StartsAt, DateTimeKind.Unspecified);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Promotions.SaveAsync(null, input, f.Owner, default));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Promotions.SetTripMethodsAsync(f.Trip.TripId, [], f.Owner, default));
        Assert.Equal(0, await f.Db.Promotions.CountAsync());
    }

    [Fact]
    public async Task Cash_only_promotion_has_no_online_link_and_confirms_or_expires_without_provider_lookup()
    {
        await using var f = await Fixture.Create();
        await f.Promotions.SetTripMethodsAsync(f.Trip.TripId, [CheckoutPaymentMethods.Cash, CheckoutPaymentMethods.MobileBanking], f.Owner, default);
        var p = await f.Promote(CheckoutPaymentMethods.Cash);
        var first = await f.Book(p.Id, CheckoutPaymentMethods.Cash, 950);
        Assert.Equal("", first.PaymentUrl); Assert.Null(first.Booking.PaymentIntentClientSecret); Assert.Equal(0, f.Payment.Calls);
        var confirmed = await f.Bookings.ConfirmCashAsync(first.Booking.Id, f.Owner);
        Assert.Equal("Cash", confirmed!.PaymentMethod); Assert.Equal("Confirmed", confirmed.Status);
        var second = await f.Book(p.Id, CheckoutPaymentMethods.Cash, 950);
        f.Time.Now = f.Time.Now.AddDays(2);
        Assert.Equal(BookingExpirationOutcome.Cancelled, await f.Bookings.ExpireBookingAsync(second.Booking.Id));
        Assert.Equal(0, f.Payment.Verifications);
        var third = await f.Book(p.Id, CheckoutPaymentMethods.Cash, 950);
        await f.Db.Organizers.Where(o => o.Id == f.Owner).ExecuteUpdateAsync(u => u.SetProperty(o => o.AcceptCash, false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Bookings.ConfirmCashAsync(third.Booking.Id, f.Owner));
    }

    [Fact]
    public async Task Online_promotion_cannot_be_cash_confirmed_and_paid_amount_uses_discounted_snapshot()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        var booking = (await f.Book(p.Id, CheckoutPaymentMethods.MobileBanking, 950)).Booking;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Bookings.ConfirmCashAsync(booking.Id, f.Owner));
        f.Payment.Paid = true;
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        Assert.Equal(950, f.Payment.VerifiedAmount);
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        Assert.Equal("Beam", (await f.Bookings.GetBookingByIdAsync(booking.Id))!.PaymentMethod);
    }

    [Fact]
    public async Task Provider_failure_rolls_back_reservation_and_promotion_snapshot()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        f.Payment.Fail = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => f.Book(p.Id, CheckoutPaymentMethods.MobileBanking, 950));
        Assert.Equal(0, await f.Db.Bookings.CountAsync());
    }

    [Fact]
    public async Task Competing_promotion_edit_cannot_change_a_booking_already_creating_its_checkout()
    {
        await using var f = await Fixture.Create();
        var p = await f.Promote();
        f.Payment.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Payment.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var bookingTask = f.Book(p.Id, CheckoutPaymentMethods.MobileBanking, 950);
        await f.Payment.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await using var db2 = new StrayCatDbContext(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(f.Connection).Options);
        var updater = new PromotionService(db2, f.Config, f.Time, new(db2, f.Config, f.Time));
        p.DiscountValue = 10;
        var editTask = updater.SaveAsync(p.Id, p, f.Owner, default);
        f.Payment.Release.SetResult();
        var booking = await bookingTask;
        await editTask;
        Assert.Equal(50, booking.Booking.DiscountAmount);
        Assert.Equal(100, (await f.Pricing.QuoteAsync(f.Request(p.Id))).DiscountAmount);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Payment : IPaymentService
    {
        public int Calls, Verifications;
        public decimal Amount, VerifiedAmount;
        public bool Fail, Paid;
        public string[] Methods = [];
        public TaskCompletionSource? Entered, Release;
        public async Task<string> CreateCheckoutAsync(string name, int id, string reference, decimal amount, decimal price,
            int quantity, string image, DateTime? deadline, IReadOnlyCollection<string> methods, CancellationToken ct = default)
        {
            Calls++; Amount = amount; Methods = methods.ToArray();
            Entered?.TrySetResult(); if (Release != null) await Release.Task.WaitAsync(ct);
            if (Fail) throw new HttpRequestException("Test provider failure");
            return "https://pay.beamcheckout.com/merchant/link_123";
        }
        public Task<bool> VerifyPaymentAsync(string id, string reference, decimal amount, string url)
        { Verifications++; VerifiedAmount = amount; return Task.FromResult(Paid); }
        public Task<string> CreatePaymentIntentAsync(decimal amount, string currency = "thb") => throw new NotSupportedException();
        public Task<string> CreatePaymentUrl(string name, int id, string reference, decimal amount, decimal price, int quantity, string image) => throw new NotSupportedException();
        public Task<bool> ConfirmPaymentAsync(string id, int booking, string reference) => throw new NotSupportedException();
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public StrayCatDbContext Db = null!;
        public TripService Trips = null!;
        public TripDto Trip = null!;
        public CheckoutPricingService Pricing = null!;
        public PromotionService Promotions = null!;
        public BookingService Bookings = null!;
        public Payment Payment = new();
        public Clock Time = new();
        public IConfigurationRoot Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Payment:AllowedMethods:Card"] = "true", ["Payment:AllowedMethods:EWallets"] = "true" }).Build();
        public int Owner;
        public string Connection = "", Schema = "";
        public static async Task<Fixture> Create()
        {
            var original = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use isolated PostgreSQL runner.");
            Assert.Contains("straycat_og_tests", original);
            var f = new Fixture { Schema = "promotion_" + Guid.NewGuid().ToString("N") };
            await using var admin = new NpgsqlConnection(original); await admin.OpenAsync();
            await using (var command = new NpgsqlCommand($"CREATE SCHEMA {f.Schema}", admin)) await command.ExecuteNonQueryAsync();
            f.Connection = new NpgsqlConnectionStringBuilder(original) { SearchPath = f.Schema }.ConnectionString;
            f.Db = new(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(f.Connection).Options);
            await f.Db.Database.ExecuteSqlRawAsync(f.Db.Database.GenerateCreateScript());
            var owner = new Organizer { Name = "Owner", Email = "owner@example.test", IsActive = true, AcceptCash = true };
            f.Db.Organizers.Add(owner); await f.Db.SaveChangesAsync(); f.Owner = owner.Id;
            f.Trips = new(f.Db); f.Trip = await f.Trips.CreateTripAsync(f.NewTrip(), f.Owner);
            f.Pricing = new(f.Db, f.Config, f.Time); f.Promotions = new(f.Db, f.Config, f.Time, f.Pricing);
            f.Bookings = new(f.Db, new ReferenceCodeGenerator(), f.Config, f.Payment, null!, f.Time,
                Options.Create(new BookingPaymentSettings { ExpirationEnabled = true }));
            return f;
        }
        public TripDto NewTrip() => new() { Title = "Trip1", Price = 1000, Currency = "THB", MaxGuests = 20,
            StartDate = Time.Now.AddDays(30).UtcDateTime, EndDate = Time.Now.AddDays(31).UtcDateTime };
        public PromotionWriteDto Terms() => new() { Name = "Bank offer", DiscountValue = 5, IsActive = true,
            StartsAt = Time.Now.AddHours(-1).UtcDateTime, PaymentMethodCodes = [CheckoutPaymentMethods.MobileBanking] };
        public CheckoutQuoteRequest Request(int? promotion = null) => new() { TripId = Trip.TripId, GuestCount = 1, PromotionId = promotion };
        public async Task<PromotionDto> Promote(params string[] methods)
        {
            var input = Terms(); if (methods.Length > 0) input.PaymentMethodCodes = methods.ToList();
            var p = await Promotions.SaveAsync(null, input, Owner, default);
            await Promotions.AssignAsync(Trip.TripId, p.Id, Owner, false, default);
            return await Promotions.GetAsync(p.Id, Owner, default);
        }
        public Task<CreateBookingResponse> Book(int? promotion, string? method, decimal? expected = null) => Bookings.CreateBookingAsync(new()
        { TripId = Trip.TripId, GuestCount = 1, TotalPrice = 1000, ExpectedGrandTotal = expected, PromotionId = promotion,
            CheckoutPaymentMethodCode = method, CustomerName = "Customer", CustomerEmail = "customer@example.test" });
        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await using var admin = new NpgsqlConnection(Connection); await admin.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP SCHEMA {Schema} CASCADE", admin); await command.ExecuteNonQueryAsync();
        }
    }
}
