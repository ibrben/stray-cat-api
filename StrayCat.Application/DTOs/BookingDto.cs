namespace StrayCat.Application.DTOs
{
    public class BookingDto
    {
        public int Id { get; set; }
        public int TripId { get; set; }
        public int? TripDateId { get; set; }
        public DateTime? SelectedStartDate { get; set; }
        public DateTime? SelectedEndDate { get; set; }
        public string ReferenceCode { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string CustomerPhoneNo { get; set; } = string.Empty;
        public string CustomerEmail { get; set; } = string.Empty;
        public int GuestCount { get; set; }
        public string Notes { get; set; } = string.Empty;
        public decimal TotalPrice { get; set; }
        public decimal ServiceFee { get; set; }
        public decimal GrandTotal { get; set; }
        public int? PromotionId { get; set; }
        public string? PromotionName { get; set; }
        public string? PromotionDiscountType { get; set; }
        public decimal? PromotionDiscountValue { get; set; }
        public decimal? PromotionMinimumSubtotal { get; set; }
        public decimal? PromotionMaximumDiscountAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal? UnitPrice { get; set; }
        public string? CurrencyCode { get; set; }
        public string? CheckoutPaymentMethodCode { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? PaymentMethod { get; set; }
        public int? CashConfirmedByUserId { get; set; }
        public DateTime? CashConfirmedAt { get; set; }
        public bool PaymentReviewRequired { get; set; }
        public string? AdditionalPaymentConfirmationId { get; set; }
        public DateTime? AdditionalPaymentReceivedAt { get; set; }

        public DateTime? PaymentDueAt { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? CancellationReason { get; set; }
        public string? LatePaymentConfirmationId { get; set; }
        public DateTime? LatePaymentReceivedAt { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public string? PaymentIntentClientSecret { get; set; }
        public string? IdCard { get; set; }
        
        // Trip details for response
        public TripSummaryDto? Trip { get; set; }
    }

    public class CreateBookingDto
    {
        public int? PromotionId { get; set; }
        public string? CheckoutPaymentMethodCode { get; set; }
        public decimal? ExpectedGrandTotal { get; set; }
        public int TripId { get; set; }
        public int? TripDateId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string CustomerPhoneNo { get; set; } = string.Empty;
        public string CustomerEmail { get; set; } = string.Empty;
        public int GuestCount { get; set; }
        public string Notes { get; set; } = string.Empty;
        public decimal TotalPrice { get; set; }
        public decimal ServiceFee { get; set; }
        public string? customerIDCard { get; set; }
    }

    public class CreateBookingResponse
    {
        public BookingDto Booking { get; set; } = null!;
        public string PaymentIntentClientSecret { get; set; } = string.Empty;
        public string PaymentUrl { get; set; } = string.Empty;
    }

    public class TripSummaryDto
    {
        public int TripId { get; set; }
        public int? TripDateId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string ImageUrl { get; set; } = string.Empty;
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
    }
}
