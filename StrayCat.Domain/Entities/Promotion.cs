namespace StrayCat.Domain.Entities;

public class Promotion
{
    public int Id { get; set; }
    public int OrganizerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string DiscountType { get; set; } = "Percentage";
    public decimal DiscountValue { get; set; }
    public string CurrencyCode { get; set; } = "THB";
    public decimal MinimumSubtotal { get; set; }
    public decimal? MaximumDiscountAmount { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime? EndsAt { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public ICollection<PromotionPaymentMethod> PaymentMethods { get; set; } = new List<PromotionPaymentMethod>();
    public ICollection<TripPromotion> Trips { get; set; } = new List<TripPromotion>();
}

public class PaymentMethodDefinition
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsOnline { get; set; }
}

public class PromotionPaymentMethod
{
    public int PromotionId { get; set; }
    public string PaymentMethodCode { get; set; } = string.Empty;
}

public class TripPaymentMethod
{
    public int TripId { get; set; }
    public string PaymentMethodCode { get; set; } = string.Empty;
}

public class TripPromotion
{
    public int TripId { get; set; }
    public int PromotionId { get; set; }
    public DateTime CreatedAt { get; set; }
}
