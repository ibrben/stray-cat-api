using StrayCat.Application.Interfaces;
using StrayCat.Application.DTOs;
using Microsoft.Extensions.Configuration;
using System.Text;
using System.Text.Json;
using StrayCat.Application.Settings;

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
        if (PaymentLinkId(checkoutUrl) != paymentLinkId) return false;
        var link = await GetPaymentLink(paymentLinkId);
        return link.PaymentLinkId == paymentLinkId && link.Status == "PAID" &&
            link.MerchantId == _configuration["Payment:ApiId"] && link.Url == checkoutUrl &&
            link.Order is not null && link.Order.ReferenceId == referenceCode && link.Order.Currency == "THB" &&
            link.Order.NetAmount == amount * 100;
    }

    public static string? PaymentLinkId(string? checkoutUrl)
    {
        if (!Uri.TryCreate(checkoutUrl, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !url.Host.EndsWith(".beamcheckout.com", StringComparison.OrdinalIgnoreCase)) return null;
        var id = url.AbsolutePath.TrimEnd('/').Split('/').Last();
        return System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,100}$") ? id : null;
    }

    private async Task<BeamPaymentLinkDto> GetPaymentLink(string id)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,100}$"))
            throw new ArgumentException("Invalid payment link ID.");
        var settings = Settings();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{settings.Url.TrimEnd('/')}/api/v1/payment-links/{Uri.EscapeDataString(id)}");
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.ApiId}:{settings.ApiKey}")));
        using var response = await _httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<BeamPaymentLinkDto>(await response.Content.ReadAsStringAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web))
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

    public async Task<string> CreatePaymentUrl(string productName, int productId, string refCode, decimal amount, decimal unitPrice, int quantity, string imgUrl)
    {
        var redirectUrl = BuildReturnUrl(_configuration["Frontend:Url"] ?? _configuration["FRONTEND_URL"], refCode);
        var paymentSettings = Settings();

        var request = new BeamCheckoutDto
        {
            CollectDeliveryAddress = false,
            CollectPhoneNumber = false,
            ExpiresAt = DateTime.UtcNow.AddHours(1),
            FeeType = "TRANSACTION_FEE",
            LinkSettings = new LinkSettingsDto
            {
                BuyNowPayLater = new PaymentMethodDto { IsEnabled = false },
                Card = new PaymentMethodDto { IsEnabled = paymentSettings.AllowedMethods.Card },
                CardInstallments = new CardInstallmentsDto
                {
                    IsEnabled = false,
                    Installments3m = new InstallmentOptionDto { IsEnabled = false },
                    Installments4m = new InstallmentOptionDto { IsEnabled = false },
                    Installments6m = new InstallmentOptionDto { IsEnabled = false },
                    Installments10m = new InstallmentOptionDto { IsEnabled = false }
                },
                EWallets = new PaymentMethodDto { IsEnabled = paymentSettings.AllowedMethods.EWallets },
                MobileBanking = new PaymentMethodDto { IsEnabled = paymentSettings.AllowedMethods.MobileBanking },
                QrPromptPay = new PaymentMethodDto { IsEnabled = paymentSettings.AllowedMethods.QrPromptPay }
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
                        Description = productName,
                        ImageUrl = imgUrl,
                        ItemName = productName,
                        Price = ToSatang(unitPrice),
                        ProductId = refCode,
                        Quantity = quantity,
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
        
        using var result = await _httpClient.SendAsync(requestMessage);
        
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
