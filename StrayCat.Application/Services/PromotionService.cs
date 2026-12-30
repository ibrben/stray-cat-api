using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StrayCat.Application.DTOs;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;

namespace StrayCat.Application.Services;

public class PromotionService(StrayCatDbContext db, IConfiguration configuration, TimeProvider time, CheckoutPricingService pricing)
{
    private async Task<bool> IsAdminAsync(int actor, CancellationToken ct)
    {
        var user = await db.Organizers.AsNoTracking().SingleOrDefaultAsync(o => o.Id == actor && o.IsActive, ct)
            ?? throw new UnauthorizedAccessException("An active organizer account is required.");
        return (configuration.GetSection("AdminSettings:AdminEmails").Get<List<string>>() ?? []).Contains(user.Email, StringComparer.OrdinalIgnoreCase);
    }

    private async Task AuthorizeAsync(int owner, int actor, CancellationToken ct)
    {
        var admin = await IsAdminAsync(actor, ct);
        if (owner != actor && !admin) throw new UnauthorizedAccessException("This resource belongs to another organizer.");
    }

    public async Task<List<PromotionDto>> ListAsync(int actor, CancellationToken ct)
    {
        var admin = await IsAdminAsync(actor, ct);
        var rows = await db.Promotions.AsNoTracking().AsSplitQuery().Include(p => p.PaymentMethods).Include(p => p.Trips)
            .Where(p => admin || p.OrganizerId == actor).OrderByDescending(p => p.Id).ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    public async Task<PromotionDto> GetAsync(int id, int actor, CancellationToken ct)
    {
        var p = await db.Promotions.AsNoTracking().Include(p => p.PaymentMethods).Include(p => p.Trips)
            .SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new KeyNotFoundException("Promotion not found.");
        await AuthorizeAsync(p.OrganizerId, actor, ct);
        return Map(p);
    }

    public async Task<PromotionDto> SaveAsync(int? id, PromotionWriteDto input, int actor, CancellationToken ct)
    {
        Validate(input);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        Promotion p;
        if (id.HasValue)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM promotions WHERE \"Id\" = {id.Value} FOR UPDATE", ct);
            p = await db.Promotions.Include(x => x.PaymentMethods).Include(x => x.Trips).SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new KeyNotFoundException("Promotion not found.");
            await AuthorizeAsync(p.OrganizerId, actor, ct);
        }
        else
        {
            await IsAdminAsync(actor, ct);
            p = new() { OrganizerId = actor, CreatedAt = time.GetUtcNow().UtcDateTime };
            db.Promotions.Add(p);
        }
        p.Name = input.Name.Trim(); p.Description = input.Description; p.DiscountType = input.DiscountType;
        p.DiscountValue = input.DiscountValue; p.MinimumSubtotal = input.MinimumSubtotal;
        p.MaximumDiscountAmount = input.MaximumDiscountAmount; p.CurrencyCode = input.CurrencyCode;
        p.StartsAt = input.StartsAt.ToUniversalTime(); p.EndsAt = input.EndsAt?.ToUniversalTime();
        p.IsActive = input.IsActive; p.UpdatedAt = time.GetUtcNow().UtcDateTime;
        var selected = input.PaymentMethodCodes.ToHashSet();
        foreach (var old in p.PaymentMethods.Where(m => !selected.Contains(m.PaymentMethodCode)).ToList())
        { db.PromotionPaymentMethods.Remove(old); p.PaymentMethods.Remove(old); }
        foreach (var code in selected.Except(p.PaymentMethods.Select(m => m.PaymentMethodCode)))
            p.PaymentMethods.Add(new() { PaymentMethodCode = code });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Map(p);
    }

    public async Task ArchiveAsync(int id, int actor, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM promotions WHERE \"Id\" = {id} FOR UPDATE", ct);
        var p = await db.Promotions.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new KeyNotFoundException("Promotion not found.");
        await AuthorizeAsync(p.OrganizerId, actor, ct);
        p.IsActive = false; p.UpdatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
    }

    public async Task AssignAsync(int tripId, int promotionId, int actor, bool remove, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {tripId} FOR UPDATE", ct);
        var trip = await db.Trips.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tripId, ct) ?? throw new KeyNotFoundException("Trip not found.");
        await AuthorizeAsync(trip.OrganizerId, actor, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM promotions WHERE \"Id\" = {promotionId} FOR UPDATE", ct);
        var p = await db.Promotions.AsNoTracking().SingleOrDefaultAsync(p => p.Id == promotionId, ct) ?? throw new KeyNotFoundException("Promotion not found.");
        if (p.OrganizerId != trip.OrganizerId) throw new ArgumentException("A promotion can only be assigned to trips owned by the same organizer.");
        var row = await db.TripPromotions.SingleOrDefaultAsync(x => x.TripId == tripId && x.PromotionId == promotionId, ct);
        if (remove && row != null) db.TripPromotions.Remove(row);
        if (!remove && row == null) db.TripPromotions.Add(new() { TripId = tripId, PromotionId = promotionId, CreatedAt = time.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
    }

    public async Task SetTripMethodsAsync(int tripId, IEnumerable<string> methods, int actor, CancellationToken ct)
    {
        var selected = CheckoutPricingService.ValidateMethods(methods);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {tripId} FOR UPDATE", ct);
        var trip = await db.Trips.Include(t => t.PaymentMethods).SingleOrDefaultAsync(t => t.Id == tripId, ct) ?? throw new KeyNotFoundException("Trip not found.");
        await AuthorizeAsync(trip.OrganizerId, actor, ct);
        ReplaceTripMethods(db, trip, selected);
        trip.UpdatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
    }

    internal static void ReplaceTripMethods(StrayCatDbContext db, Trip trip, IEnumerable<string> selected)
    {
        var values = selected.ToHashSet();
        foreach (var row in trip.PaymentMethods.Where(m => !values.Contains(m.PaymentMethodCode)).ToList())
        { db.TripPaymentMethods.Remove(row); trip.PaymentMethods.Remove(row); }
        foreach (var code in values.Except(trip.PaymentMethods.Select(m => m.PaymentMethodCode)))
            trip.PaymentMethods.Add(new() { PaymentMethodCode = code });
    }

    public async Task<List<PromotionOfferDto>> OffersAsync(int tripId, int? dateId, int guests, CancellationToken ct)
    {
        var request = new CheckoutQuoteRequest { TripId = tripId, TripDateId = dateId, GuestCount = guests };
        var trip = await pricing.LoadTripAsync(tripId, ct);
        pricing.Calculate(trip, null, request); // Surface invalid dates, capacity, and normal checkout errors.
        var now = time.GetUtcNow().UtcDateTime;
        var rows = await db.Promotions.AsNoTracking().AsSplitQuery().Include(p => p.PaymentMethods).Include(p => p.Trips)
            .Where(p => p.IsActive && p.StartsAt <= now && (p.EndsAt == null || p.EndsAt > now) && p.Trips.Any(t => t.TripId == tripId))
            .OrderBy(p => p.Id).ToListAsync(ct);
        var result = new List<PromotionOfferDto>();
        foreach (var p in rows)
        {
            request.PromotionId = p.Id;
            CheckoutQuoteDto quote;
            try { quote = pricing.Calculate(trip, p, request); }
            catch (ArgumentException) { continue; }
            result.Add(new() { Id = p.Id, Name = p.Name, Description = p.Description, DiscountType = p.DiscountType,
                DiscountValue = p.DiscountValue, MinimumSubtotal = p.MinimumSubtotal, MaximumDiscountAmount = p.MaximumDiscountAmount,
                StartsAt = p.StartsAt, EndsAt = p.EndsAt, Quote = quote });
        }
        return result;
    }

    private static void Validate(PromotionWriteDto p)
    {
        CheckoutPricingService.ValidateMethods(p.PaymentMethodCodes);
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Trim().Length > 200 || p.Description?.Length > 1000 || p.CurrencyCode != "THB" ||
            p.MinimumSubtotal < 0 || p.StartsAt == default || p.StartsAt.Kind == DateTimeKind.Unspecified ||
            p.EndsAt?.Kind == DateTimeKind.Unspecified || p.EndsAt <= p.StartsAt)
            throw new ArgumentException("Supply a name, THB currency, nonnegative minimum, and a valid promotion window with explicit timezones.");
        foreach (var amount in new[] { p.DiscountValue, p.MinimumSubtotal, p.MaximumDiscountAmount ?? 0 })
            if (amount >= 10000000000000000m || decimal.Round(amount, 2) != amount)
                throw new ArgumentException("Promotion amounts must fit numeric(18,2) and have at most two decimal places.");
        CheckoutPricingService.CalculateDiscount(100, p.DiscountType, p.DiscountValue, p.MaximumDiscountAmount);
    }

    private static PromotionDto Map(Promotion p) => new()
    {
        Id = p.Id, OrganizerId = p.OrganizerId, Name = p.Name, Description = p.Description, DiscountType = p.DiscountType,
        DiscountValue = p.DiscountValue, CurrencyCode = p.CurrencyCode, MinimumSubtotal = p.MinimumSubtotal,
        MaximumDiscountAmount = p.MaximumDiscountAmount, StartsAt = p.StartsAt, EndsAt = p.EndsAt, IsActive = p.IsActive,
        PaymentMethodCodes = p.PaymentMethods.Select(m => m.PaymentMethodCode).Order().ToList(),
        TripIds = p.Trips.Select(t => t.TripId).Order().ToList(), CreatedAt = p.CreatedAt, UpdatedAt = p.UpdatedAt
    };
}
