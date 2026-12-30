using Microsoft.EntityFrameworkCore;
using StrayCat.Domain.Enums;
using StrayCat.Application.Common;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;

namespace StrayCat.Application.Services
{
    public class TripService : ITripService
    {
        private readonly StrayCatDbContext _context;

        public TripService(StrayCatDbContext context)
        {
            _context = context;
        }

        public async Task<IEnumerable<TripDto>> GetAllTripsAsync()
        {
            var trips = await _context.Trips.AsNoTracking().AsSplitQuery()
                .Include(t => t.TripDates)
                .Include(t => t.TripTags)
                .Include(t => t.Bookings)
                .Include(t => t.TripImages)
                .Include(t => t.Highlights)
                .Include(t => t.Organizer)
                .Include(t => t.PaymentMethods)
                .Where(t => t.TripDates.Any(td => td.IsActive && td.StartDate > DateTime.UtcNow))
                .ToListAsync();

            return trips.Select(MapToTripDto).Select(TrimDescription);
        }

        public async Task<TripDto?> GetTripByIdAsync(int id)
        {
            var trip = await _context.Trips.AsNoTracking().AsSplitQuery()
                .Include(t => t.TripDates)
                .Include(t => t.TripTags)
                .Include(t => t.Bookings)
                .Include(t => t.TripImages)
                .Include(t => t.Highlights)
                .Include(t => t.Organizer)
                .Include(t => t.PaymentMethods)
                .FirstOrDefaultAsync(t => t.Id == id);

            return trip != null ? MapToTripDto(trip) : null;
        }

        public async Task<TripDto> CreateTripAsync(TripDto tripDto, int userId)
        {
            var dates = ReadDates(tripDto);
            ValidateDates(tripDto.ScheduleMode ?? TripScheduleMode.FixedDate, dates, creating: true);
            var trip = new Trip
            {
                Title = tripDto.Title,
                Description = tripDto.Description,
                Category = tripDto.Category,
                MaxGuests = tripDto.MaxGuests,
                Price = tripDto.Price,
                ImageUrl = tripDto.ImageUrl,
                Type = tripDto.Type,
                ScheduleMode = tripDto.ScheduleMode ?? TripScheduleMode.FixedDate,
                Location = tripDto.Location,
                Duration = string.Empty,
                Currency = tripDto.Currency ?? "THB",
                IsActive = true,
                IsPublished = tripDto.IsPublished, // New trips are not published by default
                OrganizerId = userId, // Use the authenticated user's ID
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            foreach (var date in dates ?? [])
                trip.TripDates.Add(NewDate(date));
            foreach (var code in CheckoutPricingService.ValidateMethods(tripDto.PaymentMethodCodes ?? CheckoutPaymentMethods.Online.ToList()))
                trip.PaymentMethods.Add(new() { PaymentMethodCode = code });
            _context.Trips.Add(trip);

            // Add Highlights if provided
            foreach (var highlightDto in tripDto.Highlights)
            {
                var highlight = new Highlight
                {
                    Item = highlightDto,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                trip.Highlights.Add(highlight);
            }

            await _context.SaveChangesAsync();
            return MapToTripDto(trip);
        }

        public async Task<bool> UpdateTripAsync(int id, TripDto tripDto, int userId)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {id} FOR UPDATE");
            var existingTrip = await _context.Trips
                .Include(t => t.TripDates)
                .Include(t => t.TripTags)
                .Include(t => t.Highlights)
                .Include(t => t.Bookings)
                .Include(t => t.PaymentMethods)
                .FirstOrDefaultAsync(t => t.Id == id);
            
            if (existingTrip == null)
                return false;
            
            // Check if user owns this trip
            if (existingTrip.OrganizerId != userId)
                return false;
            
            // Check if trip is published - if so, prevent updates
            // if (existingTrip.IsPublished)
            //     throw new InvalidOperationException("Cannot update a published trip. Please unpublish the trip first.");

            var mode = tripDto.ScheduleMode ?? existingTrip.ScheduleMode;
            var dates = ReadDates(tripDto);
            ValidateDates(mode, dates, creating: false);
            if (mode != existingTrip.ScheduleMode && existingTrip.Bookings.Any())
                throw new InvalidOperationException("Cannot change scheduling mode after bookings exist.");
            if (mode != existingTrip.ScheduleMode && dates == null)
                ValidateDates(mode, existingTrip.TripDates.Select(d => new TripDateDto
                { TripDateId = d.Id, StartDate = d.StartDate, EndDate = d.EndDate, IsActive = d.IsActive }).ToList(), creating: false);
            if (mode == TripScheduleMode.ChooseDate && dates == null && !existingTrip.TripDates.Any())
                throw new InvalidOperationException("ChooseDate requires at least one available date.");
            if (dates != null)
                ReplaceDates(existingTrip, dates);
            var peakGuests = existingTrip.Bookings.Where(b => b.Status != BookingStatus.Cancelled)
                .GroupBy(b => mode == TripScheduleMode.FixedDate ? (int?)null : b.TripDateId)
                .Select(g => g.Sum(b => b.GuestCount)).DefaultIfEmpty(0).Max();
            if (tripDto.MaxGuests < peakGuests)
                throw new InvalidOperationException("Capacity cannot be smaller than existing booked guests.");
            existingTrip.Title = tripDto.Title;
            if (tripDto.PaymentMethodCodes != null)
                PromotionService.ReplaceTripMethods(_context, existingTrip, CheckoutPricingService.ValidateMethods(tripDto.PaymentMethodCodes));
            existingTrip.Description = tripDto.Description;
            existingTrip.Location = tripDto.Location;
            existingTrip.Category = tripDto.Category;
            existingTrip.MaxGuests = tripDto.MaxGuests;
            existingTrip.Price = tripDto.Price;
            existingTrip.ImageUrl = string.IsNullOrEmpty(tripDto.ImageUrl) ? existingTrip.ImageUrl : tripDto.ImageUrl;
            existingTrip.Type = tripDto.Type;
            existingTrip.ScheduleMode = mode;
            existingTrip.UpdatedAt = DateTime.UtcNow;

            // Update TripTags
            // _context.TripTags.RemoveRange(existingTrip.TripTags);
            // foreach (var tagName in tripDto.Tags)
            // {
            //     var tripTag = new TripTag
            //     {
            //         TripId = existingTrip.Id,
            //         Name = tagName,
            //         CreatedAt = DateTime.UtcNow,
            //         UpdatedAt = DateTime.UtcNow
            //     };
            //     _context.TripTags.Add(tripTag);
            // }

            // Update Highlights
            _context.Highlights.RemoveRange(existingTrip.Highlights);
            foreach (var highlight in tripDto.Highlights)
            {
                var highlightEntity = new Highlight
                {
                    TripId = existingTrip.Id,
                    Item = highlight,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                _context.Highlights.Add(highlightEntity);
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        }

        public async Task<bool> DeleteTripAsync(int id, int userId)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {id} FOR UPDATE");
            var trip = await _context.Trips.FindAsync(id);
            if (trip == null)
                return false;
            
            // Check if user owns this trip
            if (trip.OrganizerId != userId)
                return false;

            if (await _context.Bookings.AnyAsync(b => b.TripId == id))
                throw new InvalidOperationException("Trips with booking history cannot be deleted. Unpublish the trip instead.");
            _context.TripPromotions.RemoveRange(await _context.TripPromotions.Where(x => x.TripId == id).ToListAsync());
            _context.TripPaymentMethods.RemoveRange(await _context.TripPaymentMethods.Where(x => x.TripId == id).ToListAsync());

            _context.Trips.Remove(trip);
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        }

        public async Task<PublishTripResponseDto> PublishTripAsync(PublishTripRequestDto request, int userId)
        {
            var trip = await _context.Trips
                .Include(t => t.Organizer)
                .FirstOrDefaultAsync(t => t.Id == request.TripId);
            
            if (trip == null)
            {
                return new PublishTripResponseDto
                {
                    TripId = request.TripId,
                    IsPublished = false,
                    Message = "Trip not found"
                };
            }
            
            // Check if user owns this trip
            if (trip.Organizer.Id != userId)
            {
                return new PublishTripResponseDto
                {
                    TripId = request.TripId,
                    IsPublished = trip.IsPublished,
                    Message = "You don't have permission to modify this trip"
                };
            }
            
            // Update the published state
            trip.IsPublished = request.State;
            trip.UpdatedAt = DateTime.UtcNow;
            
            await _context.SaveChangesAsync();
            
            var action = request.State ? "published" : "unpublished";
            return new PublishTripResponseDto
            {
                TripId = trip.Id,
                IsPublished = trip.IsPublished,
                Message = $"Trip successfully {action}"
            };
        }

        private static TripDto MapToTripDto(Trip trip)
        {
            var dates = trip.TripDates.OrderBy(d => d.StartDate).ThenBy(d => d.Id).ToList();
            var firstDate = trip.ScheduleMode == TripScheduleMode.FixedDate ? dates.FirstOrDefault(d => d.IsActive) : null;
            var totalBookedGuests = trip.Bookings.Where(b => b.Status != BookingStatus.Cancelled).Sum(b => b.GuestCount);
            
            return new TripDto
            {
                TripId = trip.Id,
                PaymentMethodCodes = trip.PaymentMethods.Select(m => m.PaymentMethodCode).Order().ToList(),
                Title = trip.Title,
                Description = trip.Description,
                MaxGuests = trip.MaxGuests,
                Price = trip.Price,
                ImageUrl = trip.ImageUrl,
                Type = trip.Type,
                ScheduleMode = trip.ScheduleMode,
                AvailableDates = dates.Select(d => {
                    var count = trip.Bookings.Where(b => b.Status != BookingStatus.Cancelled &&
                        (trip.ScheduleMode == TripScheduleMode.FixedDate || b.TripDateId == d.Id)).Sum(b => b.GuestCount);
                    return new TripDateDto { TripDateId = d.Id, StartDate = d.StartDate, EndDate = d.EndDate,
                        IsActive = d.IsActive, BookedGuests = count, RemainingGuests = Math.Max(0, trip.MaxGuests - count),
                        IsBookable = d.IsActive && d.StartDate > DateTime.UtcNow && count < trip.MaxGuests };
                }).ToList(),
                Category = trip.Category,
                StartDate = firstDate?.StartDate,
                EndDate = firstDate?.EndDate,
                Tags = trip.TripTags.Select(t => t.Name).ToList(),
                Location = trip.Location,
                Currency = trip.Currency,
                Highlights = trip.Highlights.Select(h => h.Item).ToList(),
                IsPublished = trip.IsPublished,
                Organizer = new OrganizerDto
                {
                    Id = trip.Organizer?.Id ?? 0,
                    Name = trip.Organizer?.Name ?? "N/A"
                },
                BookedGuest = totalBookedGuests
            };
        }

        private static List<TripDateDto>? ReadDates(TripDto dto)
        {
            if (dto.AvailableDates != null) return dto.AvailableDates;
            if (dto.StartDate.HasValue != dto.EndDate.HasValue)
                throw new InvalidOperationException("Both startDate and endDate are required.");
            return dto.StartDate.HasValue ? [new() { StartDate = dto.StartDate.Value, EndDate = dto.EndDate!.Value }] : null;
        }

        private static void ValidateDates(TripScheduleMode mode, List<TripDateDto>? dates, bool creating)
        {
            if (!Enum.IsDefined(mode)) throw new InvalidOperationException("Unknown scheduleMode.");
            if (mode == TripScheduleMode.ChooseDate && creating && (dates == null || dates.Count == 0))
                throw new InvalidOperationException("ChooseDate requires at least one available date.");
            if (dates == null) return;
            if (dates.Any(d => d == null)) throw new InvalidOperationException("Date options cannot contain null entries.");
            if (mode == TripScheduleMode.FixedDate && dates.Count > 1)
                throw new InvalidOperationException("FixedDate accepts one date range; use ChooseDate for multiple dates.");
            if (mode == TripScheduleMode.ChooseDate && dates.Count == 0)
                throw new InvalidOperationException("ChooseDate requires at least one available date.");
            if (dates.Count > 366) throw new InvalidOperationException("At most 366 date options are supported.");
            if (dates.Any(d => (mode == TripScheduleMode.ChooseDate && (d.StartDate.Kind == DateTimeKind.Unspecified || d.EndDate.Kind == DateTimeKind.Unspecified)) || d.EndDate < d.StartDate || (mode == TripScheduleMode.ChooseDate && d.EndDate == d.StartDate)))
                throw new InvalidOperationException("ChooseDate options require a timezone and endDate after startDate; fixed-date ranges cannot end before they start.");
            if (dates.Select(d => (Utc(d.StartDate), Utc(d.EndDate))).Distinct().Count() != dates.Count)
                throw new InvalidOperationException("Duplicate date options are not allowed.");
            if (dates.Where(d => d.TripDateId.HasValue).Select(d => d.TripDateId).Distinct().Count() != dates.Count(d => d.TripDateId.HasValue))
                throw new InvalidOperationException("Duplicate tripDateId.");
            if (creating && dates.Any(d => d.TripDateId.HasValue))
                throw new InvalidOperationException("New date options must omit tripDateId.");
        }

        private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();

        private static TripDate NewDate(TripDateDto date) => new()
        {
            StartDate = Utc(date.StartDate), EndDate = Utc(date.EndDate), IsActive = date.IsActive,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };

        private void ReplaceDates(Trip trip, List<TripDateDto> dates)
        {
            // Preserve IDs when the legacy editor sends only startDate/endDate.
            if (trip.ScheduleMode == TripScheduleMode.FixedDate && dates.Count == 1 && !dates[0].TripDateId.HasValue && trip.TripDates.Count == 1)
                dates[0].TripDateId = trip.TripDates.Single().Id;
            foreach (var date in dates.Where(d => d.TripDateId.HasValue))
                if (!trip.TripDates.Any(d => d.Id == date.TripDateId))
                    throw new InvalidOperationException("tripDateId does not belong to this trip.");
            foreach (var old in trip.TripDates.ToList())
            {
                var replacement = dates.SingleOrDefault(d => d.TripDateId == old.Id);
                var booked = trip.Bookings.Any(b => b.TripDateId == old.Id || b.TripDateId == null);
                if (booked && (replacement == null || Utc(replacement.StartDate) != old.StartDate || Utc(replacement.EndDate) != old.EndDate))
                    throw new InvalidOperationException("Booked dates cannot be removed or rescheduled; deactivate the date instead.");
                if (replacement == null) { _context.TripDates.Remove(old); continue; }
                old.StartDate = Utc(replacement.StartDate); old.EndDate = Utc(replacement.EndDate);
                old.IsActive = replacement.IsActive; old.UpdatedAt = DateTime.UtcNow;
            }
            foreach (var date in dates.Where(d => !d.TripDateId.HasValue)) trip.TripDates.Add(NewDate(date));
        }

        private static TripDto TrimDescription(TripDto trip)
        {
            trip.Description = trip.Description.Substring(0, Math.Min(trip.Description.Length, 150));
            return trip;
        }
    }
}
