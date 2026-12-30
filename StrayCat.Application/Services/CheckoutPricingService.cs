using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StrayCat.Application.DTOs;
using StrayCat.Application.Settings;
using StrayCat.Domain.Entities;
using StrayCat.Domain.Enums;
using StrayCat.Infrastructure.Data;

namespace StrayCat.Application.Services;

public class CheckoutPricingService(StrayCatDbContext db, IConfiguration configuration, TimeProvider time)
{
    public async Task<CheckoutQuoteDto> QuoteAsync(CheckoutQuoteRequest request, CancellationToken ct = default)
    {
        var trip = await LoadTripAsync(request.TripId, ct);
        Promotion? promotion = null;
        if (request.PromotionId.HasValue)
        {
            promotion = await db.Promotions.AsNoTracking().Include(p => p.PaymentMethods).Include(p => p.Trips)
                .SingleOrDefaultAsync(p => p.Id == request.PromotionId, ct)
                ?? throw new ArgumentException("Promotion not found.");
        }
        return Calculate(trip, promotion, request);
    }

    internal async Task<Trip> LoadTripAsync(int tripId, CancellationToken ct) =>
        await db.Trips.AsNoTracking().AsSplitQuery().Include(t => t.TripDates).Include(t => t.Bookings)
            .Include(t => t.Organizer).Include(t => t.PaymentMethods).SingleOrDefaultAsync(t => t.Id == tripId, ct)
            ?? throw new ArgumentException("Trip not found.");

    internal CheckoutQuoteDto Calculate(Trip trip, Promotion? promotion, CheckoutQuoteRequest request)
    {
        if (request.GuestCount <= 0) throw new ArgumentException("Guest count must be at least 1.");
        var now = time.GetUtcNow().UtcDateTime;
        var date = BookingService.SelectDate(trip, request.TripDateId, now);
        BookingService.EnsureCapacity(trip, date, request.GuestCount);
        // Empty legacy currency was previously charged in THB by the adapter.
        var currency = string.IsNullOrWhiteSpace(trip.Currency) ? "THB" : trip.Currency.ToUpperInvariant();
        if (currency != "THB") throw new ArgumentException("Checkout currently supports THB only.");
        var subtotal = (decimal)trip.Price * request.GuestCount;
        if (subtotal <= 0) throw new ArgumentException("The trip price must be positive.");
        if (subtotal >= 10000000000000000m) throw new ArgumentException("The subtotal exceeds the supported checkout amount.");
        var available = AvailableMethods(trip);
        decimal discount = 0;
        if (promotion != null)
        {
            if (!promotion.IsActive || promotion.StartsAt > now || promotion.EndsAt <= now ||
                promotion.OrganizerId != trip.OrganizerId || promotion.CurrencyCode != currency ||
                !promotion.Trips.Any(t => t.TripId == trip.Id))
                throw new ArgumentException("This promotion is not available for this trip.");
            if (subtotal < promotion.MinimumSubtotal) throw new ArgumentException("The promotion minimum subtotal has not been met.");
            discount = CalculateDiscount(subtotal, promotion.DiscountType, promotion.DiscountValue, promotion.MaximumDiscountAmount);
            if (discount <= 0 || discount >= subtotal) throw new ArgumentException("This promotion does not produce a valid payable amount.");
            available = available.Intersect(promotion.PaymentMethods.Select(m => m.PaymentMethodCode)).ToList();
        }
        if (available.Count == 0) throw new ArgumentException("No accepted payment methods are currently available.");
        if (request.CheckoutPaymentMethodCode != null && !available.Contains(request.CheckoutPaymentMethodCode))
            throw new ArgumentException("The selected payment method is not accepted for this checkout. Clear the promotion to use the trip's normal payment methods.");
        return new()
        {
            TripId = trip.Id, TripDateId = date.Id, GuestCount = request.GuestCount, UnitPrice = trip.Price, CurrencyCode = currency,
            TotalPrice = subtotal, DiscountAmount = discount, GrandTotal = subtotal - discount,
            PromotionId = promotion?.Id, PromotionName = promotion?.Name,
            CheckoutPaymentMethodCode = request.CheckoutPaymentMethodCode, AvailablePaymentMethodCodes = available
        };
    }

    public List<string> AvailableMethods(Trip trip)
    {
        var settings = new PaymentSettings();
        configuration.GetSection("Payment").Bind(settings);
        var globallyAvailable = new List<string>();
        if (settings.AllowedMethods.Card) globallyAvailable.Add(CheckoutPaymentMethods.Card);
        if (settings.AllowedMethods.QrPromptPay) globallyAvailable.Add(CheckoutPaymentMethods.QrPromptPay);
        if (settings.AllowedMethods.MobileBanking) globallyAvailable.Add(CheckoutPaymentMethods.MobileBanking);
        if (settings.AllowedMethods.EWallets) globallyAvailable.Add(CheckoutPaymentMethods.EWallets);
        if (trip.Organizer is { IsActive: true, AcceptCash: true }) globallyAvailable.Add(CheckoutPaymentMethods.Cash);
        return trip.PaymentMethods.Select(m => m.PaymentMethodCode).Intersect(globallyAvailable).Order().ToList();
    }

    public static decimal CalculateDiscount(decimal subtotal, string type, decimal value, decimal? cap)
    {
        if (value <= 0 || (type != "FixedAmount" && type != "Percentage") || (type == "Percentage" && value > 100) ||
            (cap.HasValue && (cap <= 0 || type != "Percentage")))
            throw new ArgumentException("Invalid promotion discount rules.");
        var amount = decimal.Round(type == "Percentage" ? subtotal * value / 100m : value, 2, MidpointRounding.AwayFromZero);
        return Math.Min(subtotal, cap.HasValue ? Math.Min(amount, cap.Value) : amount);
    }

    public static List<string> ValidateMethods(IEnumerable<string>? methods)
    {
        var values = methods?.ToList() ?? throw new ArgumentException("paymentMethodCodes is required.");
        if (values.Count == 0 || values.Any(m => !CheckoutPaymentMethods.IsKnown(m)) || values.Distinct().Count() != values.Count)
            throw new ArgumentException("Select one or more distinct supported payment method codes.");
        return values;
    }
}
