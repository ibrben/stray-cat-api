using System.ComponentModel.DataAnnotations;

namespace StrayCat.Application.DTOs;

public class PromotionWriteDto
{
    [Required, StringLength(200)] public string Name { get; set; } = string.Empty;
    [StringLength(1000)] public string? Description { get; set; }
    public string DiscountType { get; set; } = "Percentage";
    public decimal DiscountValue { get; set; }
    public string CurrencyCode { get; set; } = "THB";
    public decimal MinimumSubtotal { get; set; }
    public decimal? MaximumDiscountAmount { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime? EndsAt { get; set; }
    public bool IsActive { get; set; }
    public List<string> PaymentMethodCodes { get; set; } = [];
}

public class PromotionDto : PromotionWriteDto
{
    public int Id { get; set; }
    public int OrganizerId { get; set; }
    public List<int> TripIds { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class CheckoutQuoteRequest
{
    public int TripId { get; set; }
    public int? TripDateId { get; set; }
    [Range(1, int.MaxValue)] public int GuestCount { get; set; } = 1;
    public int? PromotionId { get; set; }
    public string? CheckoutPaymentMethodCode { get; set; }
}

public class CheckoutQuoteDto
{
    public int TripId { get; set; }
    public int TripDateId { get; set; }
    public int GuestCount { get; set; }
    public decimal UnitPrice { get; set; }
    public string CurrencyCode { get; set; } = "THB";
    public decimal TotalPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal ServiceFee { get; set; }
    public decimal GrandTotal { get; set; }
    public int? PromotionId { get; set; }
    public string? PromotionName { get; set; }
    public string? CheckoutPaymentMethodCode { get; set; }
    public List<string> AvailablePaymentMethodCodes { get; set; } = [];
}

public class PromotionOfferDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string DiscountType { get; set; } = string.Empty;
    public decimal DiscountValue { get; set; }
    public decimal MinimumSubtotal { get; set; }
    public decimal? MaximumDiscountAmount { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime? EndsAt { get; set; }
    public CheckoutQuoteDto Quote { get; set; } = new();
}

public class TripPaymentMethodsDto
{
    public List<string> PaymentMethodCodes { get; set; } = [];
}
