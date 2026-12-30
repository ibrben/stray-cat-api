using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StrayCat.Application.Common;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using StrayCat.Domain.Entities;
using StrayCat.Domain.Enums;
using StrayCat.Infrastructure.Data;
using Xunit;

[Collection("Trip scheduling database")]
public class TripScheduleTests
{
    [Fact]
    public async Task Contributor_can_create_multiple_dates_and_list_detail_identify_customer_choice()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        f.Db.ChangeTracker.Clear();
        var detail = (await f.Trips.GetTripByIdAsync(trip.TripId))!;
        Assert.Equal(2, detail.AvailableDates!.Count);
        Assert.All(detail.AvailableDates, d => { Assert.True(d.TripDateId > 0); Assert.True(d.IsBookable); });
        Assert.True(detail.RequiresDateSelection);
        Assert.Equal("Contributor highlight", Assert.Single(detail.Highlights));
        Assert.Null(detail.StartDate);
        var json = JsonSerializer.Serialize(detail);
        Assert.Contains("\"scheduleMode\":\"ChooseDate\"", json);
        Assert.Contains("\"requiresDateSelection\":true", json);
        var listed = (await f.Trips.GetAllTripsAsync()).Single(t => t.TripId == trip.TripId);
        Assert.Equal(2, listed.AvailableDates!.Count);
        Assert.Equal(detail.ScheduleMode, listed.ScheduleMode);
    }

    [Fact]
    public async Task Legacy_fixed_date_creation_and_booking_without_date_id_still_work()
    {
        await using var f = await Fixture.Create();
        var dto = f.Choose(); dto.ScheduleMode = null; dto.AvailableDates = null;
        dto.StartDate = Future(1); dto.EndDate = Future(1).AddHours(2);
        var trip = await f.Trips.CreateTripAsync(dto, f.Owner);
        Assert.Equal(TripScheduleMode.FixedDate, trip.ScheduleMode);
        Assert.False(trip.RequiresDateSelection);
        Assert.Equal(dto.StartDate, trip.StartDate);
        var booking = await f.Book(trip.TripId);
        Assert.Equal(trip.AvailableDates!.Single().TripDateId, booking.Booking.TripDateId);
        Assert.Equal(dto.StartDate, booking.Booking.SelectedStartDate);
        f.Db.ChangeTracker.Clear();
        Assert.Equal(dto.StartDate, (await f.Bookings.GetBookingByIdAsync(booking.Booking.Id))!.Trip!.StartDate);
    }

    [Fact]
    public async Task Selection_must_be_from_this_trip_active_future_and_explicit_for_choose_date()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        var other = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(trip.TripId));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(trip.TripId, other.AvailableDates![0].TripDateId));
        var date = await f.Db.TripDates.SingleAsync(d => d.Id == trip.AvailableDates![0].TripDateId);
        date.IsActive = false; await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(trip.TripId, date.Id));
        date.IsActive = true; date.StartDate = Future(-2); date.EndDate = Future(-1); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Book(trip.TripId, date.Id));
        Assert.Equal(0, f.Payment.Calls);
    }

    [Fact]
    public async Task Capacity_is_per_date_and_selected_date_survives_reads_and_contributor_edits()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        var first = trip.AvailableDates![0]; var second = trip.AvailableDates[1];
        var booking = await f.Book(trip.TripId, first.TripDateId, 2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Book(trip.TripId, first.TripDateId));
        await f.Book(trip.TripId, second.TripDateId, 2);
        trip = (await f.Trips.GetTripByIdAsync(trip.TripId))!;
        Assert.All(trip.AvailableDates!, d => { Assert.Equal(0, d.RemainingGuests); Assert.False(d.IsBookable); });
        trip.Title = "Updated title";
        Assert.True(await f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner));
        f.Db.ChangeTracker.Clear();
        var stored = (await f.Bookings.GetBookingByIdAsync(booking.Booking.Id))!;
        Assert.Equal(first.TripDateId, stored.TripDateId);
        Assert.Equal(first.StartDate, stored.SelectedStartDate);
        Assert.Equal(first.StartDate, stored.Trip!.StartDate);
        trip.AvailableDates![0].StartDate = Future(10);
        trip.AvailableDates[0].EndDate = Future(10).AddHours(2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner));
        f.Db.ChangeTracker.Clear();
        Assert.Equal(first.StartDate, (await f.Trips.GetTripByIdAsync(trip.TripId))!.AvailableDates![0].StartDate);
    }

    [Fact]
    public async Task Contributor_update_roundtrips_ids_adds_dates_and_can_deactivate_booked_date()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        var id = trip.AvailableDates![0].TripDateId;
        await f.Book(trip.TripId, id);
        trip.AvailableDates[0].IsActive = false;
        trip.AvailableDates.Add(new() { StartDate = Future(3), EndDate = Future(3).AddHours(2) });
        Assert.True(await f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner));
        f.Db.ChangeTracker.Clear();
        trip = (await f.Trips.GetTripByIdAsync(trip.TripId))!;
        Assert.Equal(3, trip.AvailableDates!.Count);
        Assert.False(trip.AvailableDates.Single(d => d.TripDateId == id).IsActive);
        trip.AvailableDates.RemoveAll(d => d.TripDateId == id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner));
    }

    [Fact]
    public async Task Invalid_or_duplicate_date_options_fail_before_any_trip_is_saved()
    {
        await using var f = await Fixture.Create();
        var dto = f.Choose(); dto.AvailableDates = [];
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.CreateTripAsync(dto, f.Owner));
        dto = f.Choose(); dto.AvailableDates![1] = dto.AvailableDates[0];
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.CreateTripAsync(dto, f.Owner));
        dto = f.Choose(); dto.AvailableDates![0].EndDate = dto.AvailableDates[0].StartDate;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.CreateTripAsync(dto, f.Owner));
        dto = f.Choose(); dto.ScheduleMode = TripScheduleMode.FixedDate;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.CreateTripAsync(dto, f.Owner));
        Assert.Equal(0, await f.Db.Trips.CountAsync(t => t.OrganizerId == f.Owner));
    }

    [Fact]
    public async Task Concurrent_bookings_cannot_oversell_the_same_date()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        async Task<bool> Attempt()
        {
            await using var db = new StrayCatDbContext(new DbContextOptionsBuilder<StrayCatDbContext>()
                .UseNpgsql(f.Db.Database.GetConnectionString()).Options);
            var service = new BookingService(db, new ReferenceCodeGenerator(), new ConfigurationBuilder().Build(), new Payment(), null!);
            try
            {
                await service.CreateBookingAsync(new() { TripId = trip.TripId, TripDateId = trip.AvailableDates![0].TripDateId,
                    GuestCount = 2, CustomerName = "Guest", CustomerEmail = "guest@example.test", TotalPrice = 200 });
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }
        var outcomes = await Task.WhenAll(Attempt(), Attempt());
        Assert.Single(outcomes, success => success);
        Assert.Equal(2, await f.Db.Bookings.Where(b => b.TripId == trip.TripId).SumAsync(b => b.GuestCount));
    }

    [Fact]
    public async Task Legacy_date_only_same_day_payload_remains_accepted()
    {
        await using var f = await Fixture.Create();
        var dto = JsonSerializer.Deserialize<TripDto>("""
            {"title":"Legacy day trip","startDate":"2030-02-02","endDate":"2030-02-02","maxGuests":2}
            """)!;
        var trip = await f.Trips.CreateTripAsync(dto, f.Owner);
        Assert.Equal(DateTimeKind.Utc, trip.StartDate!.Value.Kind);
        Assert.Equal(trip.StartDate, trip.EndDate);
    }

    [Fact]
    public async Task Schedule_updates_enforce_ownership_mode_capacity_and_foreign_date_ids()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        Assert.False(await f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner + 100000));
        var other = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        trip.AvailableDates![0].TripDateId = other.AvailableDates![0].TripDateId;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner));
        f.Db.ChangeTracker.Clear();
        trip = (await f.Trips.GetTripByIdAsync(trip.TripId))!;
        await f.Book(trip.TripId, trip.AvailableDates![0].TripDateId, 2);
        trip.MaxGuests = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner));
        f.Db.ChangeTracker.Clear();
        trip = (await f.Trips.GetTripByIdAsync(trip.TripId))!;
        trip.ScheduleMode = TripScheduleMode.FixedDate; trip.AvailableDates = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Trips.UpdateTripAsync(trip.TripId, trip, f.Owner));
    }

    [Fact]
    public async Task Json_contract_accepts_choose_date_and_normalizes_explicit_offset_to_utc()
    {
        await using var f = await Fixture.Create();
        var dto = JsonSerializer.Deserialize<TripDto>("""
            {"title":"Morning session","maxGuests":2,"scheduleMode":"ChooseDate","availableDates":[
              {"startDate":"2030-05-10T09:00:00+07:00","endDate":"2030-05-10T12:00:00+07:00"}]}
            """)!;
        var trip = await f.Trips.CreateTripAsync(dto, f.Owner);
        var date = Assert.Single(trip.AvailableDates!);
        Assert.Equal(new DateTime(2030, 5, 10, 2, 0, 0, DateTimeKind.Utc), date.StartDate);
        Assert.True(trip.RequiresDateSelection);
    }

    [Fact]
    public async Task Payment_confirmation_requires_verification_and_is_idempotent()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        var booking = (await f.Book(trip.TripId, trip.AvailableDates![0].TripDateId)).Booking;
        Assert.False(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        Assert.Equal(BookingStatus.WaitingForPayment, (await f.Bookings.GetBookingByIdAsync(booking.Id))!.Status);
        f.Payment.Verified = true;
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        Assert.True(await f.Bookings.ConfirmPaymentAsync("link_123", booking.Id, booking.ReferenceCode));
        Assert.False(await f.Bookings.ConfirmPaymentAsync("different", booking.Id, booking.ReferenceCode));
        Assert.Equal(2, f.Payment.Verifications);
        f.Db.ChangeTracker.Clear();
        Assert.Equal(BookingStatus.Confirmed, (await f.Bookings.GetBookingByIdAsync(booking.Id))!.Status);
    }

    [Fact]
    public async Task Browser_cannot_choose_checkout_amount_or_manually_confirm_booking()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Bookings.CreateBookingAsync(new() {
            TripId = trip.TripId, TripDateId = trip.AvailableDates![0].TripDateId, GuestCount = 1,
            TotalPrice = 1, CustomerName = "Guest", CustomerEmail = "guest@example.test" }));
        Assert.Equal(0, f.Payment.Calls);
        var booking = (await f.Book(trip.TripId, trip.AvailableDates![0].TripDateId)).Booking;
        booking.Status = BookingStatus.Confirmed;
        await Assert.ThrowsAsync<ArgumentException>(() => f.Bookings.UpdateBookingAsync(booking.Id, booking));
    }

    [Fact]
    public async Task Checkout_uses_exact_catalog_amount_despite_browser_floating_point_noise()
    {
        await using var f = await Fixture.Create();
        var trip = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        var result = await f.Bookings.CreateBookingAsync(new() {
            TripId = trip.TripId, TripDateId = trip.AvailableDates![0].TripDateId, GuestCount = 2,
            TotalPrice = 200.00000000000001m, CustomerName = "Guest", CustomerEmail = "guest@example.test" });
        Assert.Equal(200, result.Booking.GrandTotal);
    }

    [Fact]
    public async Task Contributor_location_edit_is_persisted_in_database_and_returned_in_reads()
    {
        await using var f = await Fixture.Create();
        var created = await f.Trips.CreateTripAsync(f.Choose(), f.Owner);
        Assert.Equal("Bangkok", created.Location);
        var update = (await f.Trips.GetTripByIdAsync(created.TripId))!;
        update.Location = "Chiang Mai, Thailand";
        Assert.True(await f.Trips.UpdateTripAsync(created.TripId, update, f.Owner));

        f.Db.ChangeTracker.Clear();
        var stored = await f.Db.Trips.AsNoTracking().SingleAsync(t => t.Id == created.TripId);
        Assert.Equal("Chiang Mai, Thailand", stored.Location);
        Assert.Equal("Chiang Mai, Thailand", (await f.Trips.GetTripByIdAsync(created.TripId))!.Location);
        Assert.Equal("Chiang Mai, Thailand", (await f.Trips.GetAllTripsAsync()).Single(t => t.TripId == created.TripId).Location);
    }

    private static DateTime Future(int days) => DateTime.UtcNow.Date.AddDays(days).AddHours(10);
    private sealed class Fixture : IAsyncDisposable
    {
        public StrayCatDbContext Db = null!;
        public TripService Trips = null!;
        public BookingService Bookings = null!;
        public Payment Payment = new();
        public int Owner;
        public static async Task<Fixture> Create()
        {
            var connection = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use tests/run_blog_social_images.py --filter FullyQualifiedName~TripScheduleTests");
            Assert.Contains("straycat_og_tests", connection);
            var f = new Fixture { Db = new(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(connection).Options) };
            await f.Db.Database.EnsureCreatedAsync();
            var organizer = new Organizer { Name = "Contributor", Email = Guid.NewGuid() + "@example.test" };
            f.Db.Organizers.Add(organizer); await f.Db.SaveChangesAsync(); f.Owner = organizer.Id;
            f.Trips = new(f.Db);
            f.Bookings = new(f.Db, new ReferenceCodeGenerator(), new ConfigurationBuilder().Build(), f.Payment, null!);
            return f;
        }
        public TripDto Choose() => new() { Title = "Date choice", Description = "Choose an available date", MaxGuests = 2,
            Price = 100, Location = "Bangkok", Highlights = ["Contributor highlight"], ScheduleMode = TripScheduleMode.ChooseDate,
            AvailableDates = [new() { StartDate = Future(1), EndDate = Future(1).AddHours(2) },
                new() { StartDate = Future(2), EndDate = Future(2).AddHours(2) }] };
        public Task<CreateBookingResponse> Book(int trip, int? date = null, int guests = 1) => Bookings.CreateBookingAsync(new()
            { TripId = trip, TripDateId = date, GuestCount = guests, CustomerName = "Guest", CustomerEmail = "guest@example.test", TotalPrice = 100 * guests });
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
    private sealed class Payment : IPaymentService
    {
        public Task<string> CreateCheckoutAsync(string name, int id, string reference, decimal amount, decimal price, int quantity,
            string image, DateTime? deadline, IReadOnlyCollection<string> methods, CancellationToken ct = default)
            => CreatePaymentUrl(name, id, reference, amount, price, quantity, image);
        public int Calls, Verifications;
        public bool Verified;
        public Task<bool> VerifyPaymentAsync(string id, string reference, decimal amount, string url) { Verifications++; Assert.Equal(100, amount); return Task.FromResult(Verified); }
        public Task<string> CreatePaymentUrl(string name, int id, string reference, decimal amount, decimal unitPrice, int quantity, string image)
        { Calls++; return Task.FromResult("https://payment.example.test/checkout"); }
        public Task<string> CreatePaymentIntentAsync(decimal amount, string currency = "thb") => throw new NotSupportedException();
        public Task<bool> ConfirmPaymentAsync(string id, int booking, string reference) => Task.FromResult(true);
    }
}

[CollectionDefinition("Trip scheduling database", DisableParallelization = true)]
public class TripScheduleDatabaseCollection { }
