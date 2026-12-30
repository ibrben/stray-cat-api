using StrayCat.Application.Interfaces;
using StrayCat.Application.DTOs;
using Microsoft.Extensions.Configuration;
using System.Text;
using System.Text.Json;
using StrayCat.Application.Settings;
using StrayCat.Domain.Enums;

namespace StrayCat.Application.Services;
public class BeamPaymentService : IPaymentService
{
    private readonly IConfiguration _configuration;
    private readonly HttpClient _httpClient;

    public BeamPaymentService(IConfiguration configuration, HttpClient httpClient)
    {
        _configuration = configuration;
        _httpClient = httpClient;
        _httpClient.Timeout = TimeSpan.FromSeconds(15);
    }
    public Task<string> CreatePaymentIntentAsync(decimal amount, string currency = "thb")
    {
        throw new NotSupportedException("Use Beam hosted checkout.");
    }

    // Full booking verification also binds the immutable amount and checkout URL.
    public async Task<bool> ConfirmPaymentAsync(string confirmationId, int bookingId, string referenceCode)
    {
        var link = await GetPaymentLink(confirmationId);
        return link.Status == "PAID" && link.Order is not null && link.Order.ReferenceId == referenceCode && link.MerchantId == _configuration["Payment:ApiId"];
    }

    public async Task<bool> VerifyPaymentAsync(string paymentLinkId, string referenceCode, decimal amount, string checkoutUrl)
    {
        return await GetPaymentStateAsync(paymentLinkId, referenceCode, amount, checkoutUrl) == PaymentVerification.Paid;
    }

    public async Task<PaymentVerification> GetPaymentStateAsync(string paymentLinkId, string referenceCode, decimal amount, string checkoutUrl, CancellationToken cancellationToken = default)
    {
        if (PaymentLinkId(checkoutUrl) != paymentLinkId) return PaymentVerification.Unknown;
        var link = await GetPaymentLink(paymentLinkId, cancellationToken);
        if (link.PaymentLinkId != paymentLinkId || link.MerchantId != _configuration["Payment:ApiId"] ||
            link.Url != checkoutUrl || link.Order == null || link.Order.ReferenceId != referenceCode ||
            link.Order.Currency != "THB" || link.Order.NetAmount != amount * 100)
            return PaymentVerification.Unknown;
        return link.Status switch
        {
            "PAID" => PaymentVerification.Paid,
            "ACTIVE" or "EXPIRED" or "DISABLED" => PaymentVerification.Unpaid,
            _ => PaymentVerification.Unknown
        };
    }

    public static string? PaymentLinkId(string? checkoutUrl)
    {
        if (!Uri.TryCreate(checkoutUrl, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !url.Host.EndsWith(".beamcheckout.com", StringComparison.OrdinalIgnoreCase)) return null;
        var id = url.AbsolutePath.TrimEnd('/').Split('/').Last();
        return System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,100}$") ? id : null;
    }

    private async Task<BeamPaymentLinkDto> GetPaymentLink(string id, CancellationToken cancellationToken = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,100}$"))
            throw new ArgumentException("Invalid payment link ID.");
        var settings = Settings();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{settings.Url.TrimEnd('/')}/api/v1/payment-links/{Uri.EscapeDataString(id)}");
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.ApiId}:{settings.ApiKey}")));
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<BeamPaymentLinkDto>(await response.Content.ReadAsStringAsync(cancellationToken), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Invalid Beam payment link response.");
    }

    private PaymentSettings Settings()
    {
        var settings = new PaymentSettings();
        _configuration.GetSection("Payment").Bind(settings);
        if (!Uri.TryCreate(settings.Url, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !url.Host.EndsWith(".beamcheckout.com", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.ApiId))
            throw new InvalidOperationException("Configure Payment:Url, Payment:ApiId and Payment:ApiKey for Beam.");
        return settings;
    }

    public static long ToSatang(decimal amount)
    {
        var satang = amount * 100;
        if (satang <= 0 || satang != decimal.Truncate(satang) || satang > long.MaxValue)
            throw new ArgumentException("Beam amounts must be positive THB values with at most two decimal places.");
        return (long)satang;
    }

    public static string BuildReturnUrl(string? frontendUrl, string referenceCode)
    {
        if (!Uri.TryCreate(frontendUrl, UriKind.Absolute, out var url) ||
            (url.Scheme != "https" && !(url.Scheme == "http" && url.IsLoopback)) ||
            !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment) || !string.IsNullOrEmpty(url.UserInfo))
            throw new InvalidOperationException("Configure Frontend:Url (environment: Frontend__Url) with an HTTPS site URL, or HTTP localhost for development.");
        return $"{frontendUrl!.TrimEnd('/')}/confirm?refCode={Uri.EscapeDataString(referenceCode)}";
    }

    public Task<string> CreatePaymentUrl(string productName, int productId, string refCode, decimal amount, decimal unitPrice, int quantity, string imgUrl)
        => CreatePaymentUrlWithDeadlineAsync(productName, productId, refCode, amount, unitPrice, quantity, imgUrl,
            DateTime.UtcNow.Add(_configuration.GetSection(BookingPaymentSettings.SectionName).Get<BookingPaymentSettings>()?.PaymentWindow ?? TimeSpan.FromDays(1)));

    public Task<string> CreatePaymentUrlWithDeadlineAsync(string productName, int productId, string refCode, decimal amount, decimal unitPrice, int quantity, string imgUrl, DateTime? paymentDueAt)
    {
        var settings = Settings().AllowedMethods;
        var methods = new List<string>();
        if (settings.Card) methods.Add(CheckoutPaymentMethods.Card);
        if (settings.QrPromptPay) methods.Add(CheckoutPaymentMethods.QrPromptPay);
        if (settings.MobileBanking) methods.Add(CheckoutPaymentMethods.MobileBanking);
        if (settings.EWallets) methods.Add(CheckoutPaymentMethods.EWallets);
        return CreateCheckoutAsync(productName, productId, refCode, amount, unitPrice, quantity, imgUrl, paymentDueAt, methods);
    }

    public async Task<string> CreateCheckoutAsync(string productName, int productId, string refCode, decimal amount,
        decimal unitPrice, int quantity, string imgUrl, DateTime? paymentDueAt, IReadOnlyCollection<string> paymentMethods,
        CancellationToken cancellationToken = default)
    {
        var redirectUrl = BuildReturnUrl(_configuration["Frontend:Url"] ?? _configuration["FRONTEND_URL"], refCode);
        var paymentSettings = Settings();
        var methods = CheckoutPricingService.ValidateMethods(paymentMethods);
        if (methods.Any(m => !CheckoutPaymentMethods.Online.Contains(m)) ||
            (methods.Contains(CheckoutPaymentMethods.Card) && !paymentSettings.AllowedMethods.Card) ||
            (methods.Contains(CheckoutPaymentMethods.QrPromptPay) && !paymentSettings.AllowedMethods.QrPromptPay) ||
            (methods.Contains(CheckoutPaymentMethods.MobileBanking) && !paymentSettings.AllowedMethods.MobileBanking) ||
            (methods.Contains(CheckoutPaymentMethods.EWallets) && !paymentSettings.AllowedMethods.EWallets))
            throw new ArgumentException("The selected online payment method is unavailable.");
        if (quantity <= 0 || unitPrice <= 0) throw new ArgumentException("Invalid checkout quantity or unit price.");
        var discounted = amount != unitPrice * quantity;

        var request = new BeamCheckoutDto
        {
            CollectDeliveryAddress = false,
            CollectPhoneNumber = false,
            ExpiresAt = paymentDueAt,
            FeeType = "TRANSACTION_FEE",
            LinkSettings = new LinkSettingsDto
            {
                BuyNowPayLater = new PaymentMethodDto { IsEnabled = false },
                Card = new PaymentMethodDto { IsEnabled = methods.Contains(CheckoutPaymentMethods.Card) },
                CardInstallments = new CardInstallmentsDto
                {
                    IsEnabled = false,
                    Installments3m = new InstallmentOptionDto { IsEnabled = false },
                    Installments4m = new InstallmentOptionDto { IsEnabled = false },
                    Installments6m = new InstallmentOptionDto { IsEnabled = false },
                    Installments10m = new InstallmentOptionDto { IsEnabled = false }
                },
                EWallets = new PaymentMethodDto { IsEnabled = methods.Contains(CheckoutPaymentMethods.EWallets) },
                MobileBanking = new PaymentMethodDto { IsEnabled = methods.Contains(CheckoutPaymentMethods.MobileBanking) },
                QrPromptPay = new PaymentMethodDto { IsEnabled = methods.Contains(CheckoutPaymentMethods.QrPromptPay) }
            },
            Order = new OrderDto
            {
                Currency = "THB",
                Description = productName,
                InternalNote = $"{productName}:{refCode}",
                NetAmount = ToSatang(amount),
                OrderItems = new List<OrderItemDto>
                {
                    new OrderItemDto
                    {
                        Description = discounted ? $"{productName}: booking for {quantity} guest(s), promotion applied" : productName,
                        ImageUrl = imgUrl,
                        ItemName = productName,
                        Price = ToSatang(discounted ? amount : unitPrice),
                        ProductId = refCode,
                        Quantity = discounted ? 1 : quantity,
                        Sku = refCode
                    }
                },
                ReferenceId = refCode
            },
            RedirectUrl = redirectUrl
        };

        var credential = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{paymentSettings.ApiId}:{paymentSettings.ApiKey}"));
        
        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, $"{paymentSettings.Url.TrimEnd('/')}/api/v1/payment-links");
        requestMessage.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", credential);
        requestMessage.Content = new StringContent(JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json");
        
        using var result = await _httpClient.SendAsync(requestMessage, cancellationToken);
        
        if (!result.IsSuccessStatusCode)
        {
            var errorResponse = await result.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Beam API request failed with status {result.StatusCode}: {errorResponse}");
        }

        var response = await result.Content.ReadAsStringAsync();
        var beamResult = JsonSerializer.Deserialize<BeamCheckoutResponseDto>(response);

        if (beamResult == null || PaymentLinkId(beamResult.Url) == null)
        {
            throw new InvalidOperationException("Failed to deserialize Beam response or URL is empty");
        }

        return beamResult.Url;
    }
}
