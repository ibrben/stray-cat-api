namespace StrayCat.Application.DTOs;

public sealed class BeamPaymentLinkDto
{
    public string PaymentLinkId { get; set; } = "";
    public string MerchantId { get; set; } = "";
    public string Url { get; set; } = "";
    public string Status { get; set; } = "";
    public BeamPaymentOrderDto Order { get; set; } = new();
}

public sealed class BeamPaymentOrderDto
{
    public decimal NetAmount { get; set; }
    public string Currency { get; set; } = "";
    public string ReferenceId { get; set; } = "";
}
