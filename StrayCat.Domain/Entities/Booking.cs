using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StrayCat.Domain.Entities
{
    [Table("bookings")]
    public class Booking
    {
        public int Id { get; set; }
        
        public int TripId { get; set; }
        public int? TripDateId { get; set; }
        public TripDate? TripDate { get; set; }
        public DateTime? SelectedStartDate { get; set; }
        public DateTime? SelectedEndDate { get; set; }
        
        [Required]
        [StringLength(7)]
        [MinLength(7)]
        [RegularExpression(@"^[A-Za-z0-9]{7}$", ErrorMessage = "Reference code must be exactly 7 alphanumeric characters")]
        public string ReferenceCode { get; set; } = string.Empty;
        
        [Required]
        [StringLength(200)]
        public string CustomerName { get; set; } = string.Empty;
        
        [StringLength(20)]
        public string CustomerPhoneNo { get; set; } = string.Empty;
        
        [Required]
        [EmailAddress]
        [StringLength(255)]
        public string CustomerEmail { get; set; } = string.Empty;
        
        [Range(1, int.MaxValue, ErrorMessage = "Guest count must be at least 1")]
        public int GuestCount { get; set; }
        
        [StringLength(1000)]
        public string Notes { get; set; } = string.Empty;
        
        [Range(0, double.MaxValue, ErrorMessage = "Total price cannot be negative")]
        public decimal TotalPrice { get; set; }
        
        [Range(0, double.MaxValue, ErrorMessage = "Service fee cannot be negative")]
        public decimal ServiceFee { get; set; }
        
        [Range(0, double.MaxValue, ErrorMessage = "Grand total cannot be negative")]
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
        
        [Required]
        [StringLength(50)]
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
        public DateTime? ExpirationNextAttemptAt { get; set; }

        public DateTime CreatedAt { get; set; }
        
        public DateTime UpdatedAt { get; set; }
        
        [StringLength(255)]
        public string? PaymentIntentClientSecret { get; set; }
        
        [StringLength(20)]
        public string? IdCard { get; set; }
        
        [StringLength(100)]
        public string? PaymentConfirmationId { get; set; }
        
        // Navigation property for Trip
        public Trip Trip { get; set; } = null!;
    }
}
