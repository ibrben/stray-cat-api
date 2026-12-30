using StrayCat.Application.DTOs;

namespace StrayCat.Application.Interfaces;

public interface IPaymentService
{
    // Adapters must explicitly support method restrictions; never silently fall back to unrestricted checkout.
    Task<string> CreateCheckoutAsync(string productName, int productId, string referenceCode, decimal amount,
        decimal unitPrice, int quantity, string imageUrl, DateTime? deadline, IReadOnlyCollection<string> paymentMethods,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("This provider does not support restricted checkout.");
    Task<string> CreatePaymentIntentAsync(decimal amount, string currency = "thb");
    Task<bool> ConfirmPaymentAsync(string confirmationId, int bookingId, string referenceCode);
    // Providers must explicitly implement complete booking verification; fail closed otherwise.
    Task<bool> VerifyPaymentAsync(string paymentLinkId, string referenceCode, decimal amount, string checkoutUrl)
        => Task.FromResult(false);
    Task<PaymentVerification> GetPaymentStateAsync(string paymentLinkId, string referenceCode, decimal amount, string checkoutUrl, CancellationToken cancellationToken = default)
        => Task.FromResult(PaymentVerification.Unknown);
    Task<string> CreatePaymentUrlWithDeadlineAsync(string productName, int productId, string refCode, decimal amount, decimal unitPrice, int quantity, string imgUrl, DateTime? paymentDueAt)
        => CreatePaymentUrl(productName, productId, refCode, amount, unitPrice, quantity, imgUrl);
    Task<string> CreatePaymentUrl(string productName, int productId, string refCode, decimal amount, decimal unitPrice, int quantity, string imgUrl);
}
