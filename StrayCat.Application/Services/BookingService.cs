using Microsoft.EntityFrameworkCore;
using StrayCat.Domain.Enums;
using Microsoft.Extensions.Configuration;
using StrayCat.Application.Common;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;

namespace StrayCat.Application.Services;

public class BookingService : IBookingService
    {
        private readonly StrayCatDbContext _context;
        private readonly IReferenceCodeGenerator _referenceCodeGenerator;
        private readonly IConfiguration _configuration;
        private readonly IPaymentService _paymentService;
        private readonly ILineMessagingService _lineMessagingService;

        public BookingService(StrayCatDbContext context, IReferenceCodeGenerator referenceCodeGenerator, IConfiguration configuration, IPaymentService paymentService, ILineMessagingService lineMessagingService)
        {
            _context = context;
            _referenceCodeGenerator = referenceCodeGenerator;
            _configuration = configuration;
            _paymentService = paymentService;
            _lineMessagingService = lineMessagingService;
        }

        public async Task<IEnumerable<BookingDto>> GetAllBookingsAsync()
        {
            var bookings = await _context.Bookings
                .Include(b => b.Trip).ThenInclude(t => t.TripDates)
                .ToListAsync();

            return bookings.Select(MapToBookingDto);
        }

        public async Task<BookingDto?> GetBookingByIdAsync(int id)
        {
            var booking = await _context.Bookings.AsNoTracking()
                .Include(b => b.Trip).ThenInclude(t => t.TripDates)
                .FirstOrDefaultAsync(b => b.Id == id);

            return booking != null ? MapToBookingDto(booking) : null;
        }

        public async Task<BookingDto?> GetBookingByReferenceCodeAsync(string referenceCode)
        {
            var booking = await _context.Bookings.AsNoTracking()
                .Include(b => b.Trip).ThenInclude(t => t.TripDates)
                .FirstOrDefaultAsync(b => b.ReferenceCode == referenceCode);

            return booking != null ? MapToBookingDto(booking) : null;
        }

        public async Task<CreateBookingResponse> CreateBookingAsync(CreateBookingDto createBookingDto)
        {
            if (createBookingDto.GuestCount <= 0)
                throw new ArgumentException("Guest count must be at least 1.");
            // Serialize capacity checks and contributor schedule edits for this trip.
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {createBookingDto.TripId} FOR UPDATE");
            var trip = await _context.Trips.Include(t => t.Bookings).Include(t => t.TripDates)
                .FirstOrDefaultAsync(t => t.Id == createBookingDto.TripId);
            if (trip == null) throw new ArgumentException("Trip not found");
            var date = SelectDate(trip, createBookingDto.TripDateId);
            EnsureCapacity(trip, date, createBookingDto.GuestCount);

            // Checkout charges are calculated from the catalog, never the browser's total.
            var payable = trip.Price * createBookingDto.GuestCount;
            if (payable <= 0 || createBookingDto.ServiceFee != 0 || decimal.Round(createBookingDto.TotalPrice, 2, MidpointRounding.AwayFromZero) != payable)
                throw new ArgumentException("The price changed. Refresh the experience before paying.");

            // Generate unique reference code
            string referenceCode;
            do
            {
                referenceCode = _referenceCodeGenerator.GenerateReferenceCode();
            } while (await _context.Bookings.AnyAsync(b => b.ReferenceCode == referenceCode));

            // Create payment intent
            var paymentUrl = await _paymentService.CreatePaymentUrl(trip.Title, trip.Id, referenceCode, payable, trip.Price, createBookingDto.GuestCount, trip.ImageUrl);

            var booking = new Booking
            {
                TripId = createBookingDto.TripId,
                TripDateId = date.Id,
                SelectedStartDate = date.StartDate,
                SelectedEndDate = date.EndDate,
                ReferenceCode = referenceCode,
                CustomerName = createBookingDto.CustomerName,
                CustomerPhoneNo = createBookingDto.CustomerPhoneNo,
                CustomerEmail = createBookingDto.CustomerEmail,
                GuestCount = createBookingDto.GuestCount,
                Notes = createBookingDto.Notes,
                TotalPrice = payable,
                ServiceFee = 0,
                GrandTotal = payable,
                Status = BookingStatus.WaitingForPayment,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                PaymentIntentClientSecret = paymentUrl,
                IdCard = createBookingDto.customerIDCard
            };

            _context.Bookings.Add(booking);
            await _context.SaveChangesAsync();

            await transaction.CommitAsync();
            var createdBookingDto = await GetBookingByIdAsync(booking.Id);
            
            return new CreateBookingResponse
            {
                Booking = createdBookingDto!,
                PaymentUrl = paymentUrl
            };
        }

        public async Task<bool> UpdateBookingAsync(int id, BookingDto bookingDto)
        {
            var tripId = await _context.Bookings.Where(b => b.Id == id).Select(b => (int?)b.TripId).SingleOrDefaultAsync();
            if (tripId == null) return false;
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {tripId.Value} FOR UPDATE");
            var existingBooking = await _context.Bookings.Include(b => b.Trip).ThenInclude(t => t.Bookings)
                .Include(b => b.TripDate).SingleOrDefaultAsync(b => b.Id == id);
            if (existingBooking == null) return false;
            if (bookingDto.GuestCount <= 0) throw new ArgumentException("Guest count must be at least 1.");
            if (bookingDto.TripDateId.HasValue && bookingDto.TripDateId != existingBooking.TripDateId)
                throw new ArgumentException("Booking dates cannot be changed through this endpoint.");
            if ((bookingDto.Status != existingBooking.Status && bookingDto.Status != BookingStatus.Cancelled) ||
                bookingDto.GuestCount != existingBooking.GuestCount || bookingDto.TotalPrice != existingBooking.TotalPrice ||
                bookingDto.ServiceFee != existingBooking.ServiceFee)
                throw new ArgumentException("Payment status and checkout totals cannot be changed through booking edits.");
            if (bookingDto.Status != BookingStatus.Cancelled)
                EnsureCapacity(existingBooking.Trip, existingBooking.TripDate, bookingDto.GuestCount, id);

            existingBooking.CustomerName = bookingDto.CustomerName;
            existingBooking.CustomerPhoneNo = bookingDto.CustomerPhoneNo;
            existingBooking.CustomerEmail = bookingDto.CustomerEmail;
            existingBooking.GuestCount = bookingDto.GuestCount;
            existingBooking.Notes = bookingDto.Notes;
            existingBooking.TotalPrice = bookingDto.TotalPrice;
            existingBooking.ServiceFee = bookingDto.ServiceFee;
            existingBooking.GrandTotal = bookingDto.TotalPrice + bookingDto.ServiceFee;
            existingBooking.Status = bookingDto.Status;
            existingBooking.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        }

        public async Task<bool> DeleteBookingAsync(int id)
        {
            var booking = await _context.Bookings.FindAsync(id);
            if (booking == null)
                return false;

            // A paid booking retains its audit even if it has subsequently been cancelled.
            return await _context.Bookings.Where(b => b.Id == id && b.Status != BookingStatus.Confirmed &&
                b.PaymentMethod == null && b.PaymentConfirmationId == null && b.CashConfirmedAt == null &&
                b.CashConfirmedByUserId == null && !b.PaymentReviewRequired && b.AdditionalPaymentConfirmationId == null)
                .ExecuteDeleteAsync() > 0;
        }

        public async Task<bool> CanManageBookingAsync(int id, int actorId)
        {
            var actor = await _context.Organizers.AsNoTracking().SingleOrDefaultAsync(o => o.Id == actorId && o.IsActive);
            if (actor == null) return false;
            var admins = _configuration.GetSection("AdminSettings:AdminEmails").Get<List<string>>() ?? new();
            var isAdmin = admins.Contains(actor.Email, StringComparer.OrdinalIgnoreCase);
            return await _context.Bookings.AnyAsync(b => b.Id == id && (b.Trip.OrganizerId == actorId || isAdmin));
        }

        public async Task<BookingDto?> ConfirmCashAsync(int id, int actorId)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            // A shared actor lock makes revocation serialize with the cash operation.
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM organizers WHERE \"Id\" = {actorId} FOR SHARE");
            var actor = await _context.Organizers.AsNoTracking().SingleOrDefaultAsync(o => o.Id == actorId);
            if (actor == null || !actor.IsActive || !actor.AcceptCash)
                throw new UnauthorizedAccessException("Cash payment permission is required.");
            var tripId = await _context.Bookings.Where(b => b.Id == id).Select(b => (int?)b.TripId).SingleOrDefaultAsync();
            if (tripId == null) return null;
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM trips WHERE \"Id\" = {tripId.Value} FOR UPDATE");
            var booking = await _context.Bookings.AsNoTracking().Include(b => b.Trip).SingleOrDefaultAsync(b => b.Id == id);
            if (booking == null) return null;
            var admins = _configuration.GetSection("AdminSettings:AdminEmails").Get<List<string>>() ?? new();
            if (booking.Trip.OrganizerId != actorId && !admins.Contains(actor.Email, StringComparer.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("This booking belongs to another contributor.");
            if (booking.Status == BookingStatus.Confirmed && booking.PaymentMethod == "Cash")
                return await GetBookingByIdAsync(id);
            if (booking.Status != BookingStatus.WaitingForPayment)
                throw new InvalidOperationException("Only bookings waiting for payment can be confirmed as cash.");
            var linkId = BeamPaymentService.PaymentLinkId(booking.PaymentIntentClientSecret);
            if (linkId != null && await _paymentService.VerifyPaymentAsync(linkId, booking.ReferenceCode, booking.GrandTotal, booking.PaymentIntentClientSecret!))
            {
                await ConfirmPaymentAsync(linkId, id, booking.ReferenceCode);
                await transaction.CommitAsync();
                throw new InvalidOperationException("The customer already paid online. The booking has been confirmed; do not collect cash.");
            }
            var now = DateTime.UtcNow;
            // The compare-and-set also serializes a competing verified Beam settlement.
            var changed = await _context.Bookings.Where(b => b.Id == id && b.Status == BookingStatus.WaitingForPayment)
                .ExecuteUpdateAsync(update => update.SetProperty(b => b.Status, BookingStatus.Confirmed)
                    .SetProperty(b => b.PaymentMethod, "Cash").SetProperty(b => b.CashConfirmedByUserId, actorId)
                    .SetProperty(b => b.CashConfirmedAt, now).SetProperty(b => b.UpdatedAt, now));
            if (changed == 0) throw new InvalidOperationException("Payment status changed. Reload the booking before collecting cash.");
            await transaction.CommitAsync();
            return await GetBookingByIdAsync(id);
        }

        private async Task<bool> RecordAdditionalPaymentAsync(Booking booking, string confirmationId)
        {
            await _context.Bookings.Where(b => b.Id == booking.Id && b.PaymentMethod == "Cash")
                .ExecuteUpdateAsync(update => update.SetProperty(b => b.PaymentReviewRequired, true)
                    .SetProperty(b => b.AdditionalPaymentConfirmationId, confirmationId)
                    .SetProperty(b => b.AdditionalPaymentReceivedAt, b => b.AdditionalPaymentReceivedAt ?? DateTime.UtcNow));
            return await _context.Bookings.AnyAsync(b => b.Id == booking.Id && b.PaymentReviewRequired && b.AdditionalPaymentConfirmationId == confirmationId);
        }

        public async Task<bool> ConfirmPaymentAsync(string confirmationId, int bookingId, string referenceCode)
        {
            var booking = await _context.Bookings.AsNoTracking()
                .SingleOrDefaultAsync(b => b.Id == bookingId && b.ReferenceCode == referenceCode);
            if (booking == null) return false;
            // Duplicate webhook deliveries and browser reconciliation are harmless.
            if (booking.PaymentMethod == "Cash")
            {
                if (string.IsNullOrWhiteSpace(booking.PaymentIntentClientSecret) ||
                    !await _paymentService.VerifyPaymentAsync(confirmationId, referenceCode, booking.GrandTotal, booking.PaymentIntentClientSecret)) return false;
                return await RecordAdditionalPaymentAsync(booking, confirmationId);
            }
            if (booking.Status == BookingStatus.Confirmed) return booking.PaymentConfirmationId == confirmationId;
            if (booking.Status != BookingStatus.WaitingForPayment || string.IsNullOrWhiteSpace(booking.PaymentIntentClientSecret)) return false;
            if (!await _paymentService.VerifyPaymentAsync(confirmationId, referenceCode, booking.GrandTotal, booking.PaymentIntentClientSecret)) return false;

            var changed = await _context.Bookings.Where(b => b.Id == bookingId && b.Status == BookingStatus.WaitingForPayment)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(b => b.Status, BookingStatus.Confirmed)
                    .SetProperty(b => b.PaymentMethod, "Beam")
                    .SetProperty(b => b.PaymentConfirmationId, confirmationId)
                    .SetProperty(b => b.UpdatedAt, DateTime.UtcNow));
            if (changed == 0)
            {
                var current = await _context.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == bookingId);
                if (current == null) return false;
                if (current.PaymentMethod == "Cash")
                    return await RecordAdditionalPaymentAsync(current, confirmationId);
                return current.Status == BookingStatus.Confirmed && current.PaymentConfirmationId == confirmationId;
            }

            // A notification failure must not turn a settled payment into a failed confirmation.
            var groupId = _configuration["LineMessaging:ToGroupId"];
            if (!string.IsNullOrWhiteSpace(groupId))
            {
                try { await _lineMessagingService.SendMessageAsync(groupId, $"{booking.GuestCount} guests booked trip {booking.TripId}. Reference: {referenceCode}"); }
                catch { Console.WriteLine($"Payment confirmed; booking notification failed for {bookingId}."); }
            }
            return true;
        }

        public async Task<IEnumerable<BookingDto>> GetBookingsByTripIdAsync(int tripId)
        {
            var bookings = await _context.Bookings
                .Include(b => b.Trip).ThenInclude(t => t.TripDates)
                .Where(b => b.TripId == tripId)
                .ToListAsync();

            return bookings.Select(MapToBookingDto);
        }

        public async Task<IEnumerable<BookingDto>> GetBookingsForUserAsync(int userId, string userEmail)
        {
            // Get admin email list from configuration
            var adminEmails = _configuration.GetSection("AdminSettings:AdminEmails").Get<List<string>>() ?? new List<string>();
            
            // Check if user is admin
            var isAdmin = adminEmails.Contains(userEmail, StringComparer.OrdinalIgnoreCase);
            
            IQueryable<Booking> query;
            
            if (isAdmin)
            {
                // Admin can see all bookings
                query = _context.Bookings
                    .Include(b => b.Trip).ThenInclude(t => t.TripDates)
                    .Include(b => b.Trip).ThenInclude(t => t.Organizer);
            }
            else
            {
                // Organizer can only see bookings for their own trips
                query = _context.Bookings
                    .Include(b => b.Trip).ThenInclude(t => t.TripDates)
                    .Include(b => b.Trip).ThenInclude(t => t.Organizer)
                    .Where(b => b.Trip.OrganizerId == userId);
            }
            
            var bookings = await query.ToListAsync();
            return bookings.Select(MapToBookingDto);
        }

        private static TripDate SelectDate(Trip trip, int? tripDateId)
        {
            if (trip.ScheduleMode == TripScheduleMode.ChooseDate && !tripDateId.HasValue)
                throw new ArgumentException("tripDateId is required for ChooseDate events.");
            var date = tripDateId.HasValue ? trip.TripDates.SingleOrDefault(d => d.Id == tripDateId)
                : trip.TripDates.Count == 1 ? trip.TripDates.Single() : null;
            if (date == null) throw new ArgumentException("Select a date belonging to this trip.");
            if (!date.IsActive || date.StartDate <= DateTime.UtcNow)
                throw new ArgumentException("The selected date is no longer available.");
            return date;
        }

        private static void EnsureCapacity(Trip trip, TripDate? date, int guests, int? excludingBookingId = null)
        {
            // Legacy unassigned bookings conservatively consume capacity on all selectable dates.
            var used = trip.Bookings.Where(b => b.Id != excludingBookingId && b.Status != BookingStatus.Cancelled &&
                (trip.ScheduleMode == TripScheduleMode.FixedDate || b.TripDateId == null || b.TripDateId == date?.Id))
                .Sum(b => b.GuestCount);
            if (guests > trip.MaxGuests - used)
                throw new InvalidOperationException("Not enough available slots for the selected date.");
        }

        private static BookingDto MapToBookingDto(Booking booking)
        {
            return new BookingDto
            {
                Id = booking.Id,
                TripId = booking.TripId,
                TripDateId = booking.TripDateId,
                SelectedStartDate = booking.SelectedStartDate,
                SelectedEndDate = booking.SelectedEndDate,
                ReferenceCode = booking.ReferenceCode,
                CustomerName = booking.CustomerName,
                CustomerPhoneNo = booking.CustomerPhoneNo,
                CustomerEmail = booking.CustomerEmail,
                GuestCount = booking.GuestCount,
                Notes = booking.Notes,
                TotalPrice = booking.TotalPrice,
                ServiceFee = booking.ServiceFee,
                GrandTotal = booking.GrandTotal,
                Status = booking.Status,
                CreatedAt = booking.CreatedAt,
                UpdatedAt = booking.UpdatedAt,
                PaymentIntentClientSecret = booking.PaymentIntentClientSecret,
                IdCard = booking.IdCard,
                PaymentMethod = booking.PaymentMethod,
                CashConfirmedByUserId = booking.CashConfirmedByUserId,
                CashConfirmedAt = booking.CashConfirmedAt,
                PaymentReviewRequired = booking.PaymentReviewRequired,
                AdditionalPaymentConfirmationId = booking.AdditionalPaymentConfirmationId,
                AdditionalPaymentReceivedAt = booking.AdditionalPaymentReceivedAt,

                Trip = booking.Trip != null ? new TripSummaryDto
                {
                    TripId = booking.Trip.Id,
                    Title = booking.Trip.Title,
                    ImageUrl = booking.Trip.ImageUrl,
                    StartDate = booking.SelectedStartDate ?? (booking.Trip.TripDates.Count == 1 ? booking.Trip.TripDates.Single().StartDate : null),
                    EndDate = booking.SelectedEndDate ?? (booking.Trip.TripDates.Count == 1 ? booking.Trip.TripDates.Single().EndDate : null)
                } : null
            };
        }
    }
