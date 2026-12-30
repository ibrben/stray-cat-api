using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using StrayCat.API.Controllers;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using Xunit;
using StrayCat.Domain.Enums;

public class BeamPaymentTests
{
    [Fact]
    public async Task Promotion_checkout_is_bank_only_and_discounted_line_reconciles_exactly()
    {
        var handler = new Handler("{\"url\":\"" + Checkout + "\"}");
        var service = new BeamPaymentService(Config(), new HttpClient(handler));
        await service.CreateCheckoutAsync("Trip1", 1, "ABC1234", 284.71m, 100, 3, "", null, [CheckoutPaymentMethods.MobileBanking]);
        using var body = JsonDocument.Parse(handler.Body!);
        var methods = body.RootElement.GetProperty("linkSettings");
        Assert.True(methods.GetProperty("mobileBanking").GetProperty("isEnabled").GetBoolean());
        foreach (var code in new[] { "card", "qrPromptPay", "eWallets", "cardInstallments", "buyNowPayLater" })
            Assert.False(methods.GetProperty(code).GetProperty("isEnabled").GetBoolean());
        var order = body.RootElement.GetProperty("order");
        var total = order.GetProperty("orderItems").EnumerateArray().Sum(i => i.GetProperty("price").GetInt64() * i.GetProperty("quantity").GetInt32());
        Assert.Equal(28471, total);
        Assert.Equal(total, order.GetProperty("netAmount").GetInt64());
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateCheckoutAsync("Trip", 1, "ABC1234", 100, 100, 1, "", null, [CheckoutPaymentMethods.Card]));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateCheckoutAsync("Trip", 1, "ABC1234", 100, 100, 1, "", null, [CheckoutPaymentMethods.Cash]));
    }
    private static IConfiguration Config(string frontend = "https://homestray.example/", string? secret = null) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> {
            ["Frontend:Url"] = frontend, ["Payment:Url"] = "https://playground.api.beamcheckout.com/",
            ["Payment:ApiId"] = "merchant_test", ["Payment:ApiKey"] = "test-only-api-key",
            ["Payment:WebhookSecret"] = secret,
        }).Build();
    private const string Checkout = "https://pay.beamcheckout.com/merchant_test/link_123";
    private static string Link(string status = "PAID", decimal amount = 25000, string currency = "THB", string reference = "ABC1234", string merchant = "merchant_test", string url = Checkout, string id = "link_123") =>
        JsonSerializer.Serialize(new { paymentLinkId = id, merchantId = merchant, url, status, order = new { referenceId = reference, currency, netAmount = amount } });

    [Fact]
    public async Task Checkout_serializes_camel_case_and_uses_configured_encoded_return_url()
    {
        var handler = new Handler("{\"id\":\"link_123\",\"url\":\"" + Checkout + "\"}");
        var service = new BeamPaymentService(Config(), new HttpClient(handler));
        Assert.Equal(Checkout, await service.CreatePaymentUrl("Clay & Art", 42, "ABC1234", 250, 125, 2, "https://example.test/image.jpg"));
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("https://homestray.example/confirm?refCode=ABC1234", body.RootElement.GetProperty("redirectUrl").GetString());
        Assert.Equal(25000, body.RootElement.GetProperty("order").GetProperty("netAmount").GetInt32());
        Assert.False(body.RootElement.TryGetProperty("RedirectUrl", out _));
        Assert.Equal("https://playground.api.beamcheckout.com/api/v1/payment-links", handler.Url);
        Assert.Equal("Basic", handler.AuthScheme);
        Assert.Equal("https://example.test/confirm?refCode=A%26B", BeamPaymentService.BuildReturnUrl("https://example.test/", "A&B"));
    }

    [Fact]
    public async Task Checkout_uses_exact_booking_deadline_and_supports_expiration_pause()
    {
        var handler = new Handler("{\"url\":\"" + Checkout + "\"}");
        var service = new BeamPaymentService(Config(), new HttpClient(handler));
        var deadline = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await service.CreatePaymentUrlWithDeadlineAsync("Trip", 1, "ABC1234", 250, 125, 2, "", deadline);
        using (var body = JsonDocument.Parse(handler.Body!))
            Assert.Equal(deadline, body.RootElement.GetProperty("expiresAt").GetDateTime());
        await service.CreatePaymentUrlWithDeadlineAsync("Trip", 1, "ABC1234", 250, 125, 2, "", null);
        using (var body = JsonDocument.Parse(handler.Body!))
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("expiresAt").ValueKind);
    }

    [Theory]
    [InlineData("ACTIVE", PaymentVerification.Unpaid)]
    [InlineData("EXPIRED", PaymentVerification.Unpaid)]
    [InlineData("DISABLED", PaymentVerification.Unpaid)]
    [InlineData("PAID", PaymentVerification.Paid)]
    [InlineData("REFUNDED", PaymentVerification.Unknown)]
    [InlineData("VOIDED", PaymentVerification.Unknown)]
    [InlineData("unexpected", PaymentVerification.Unknown)]
    public async Task Cleanup_distinguishes_unpaid_from_ambiguous_or_mismatched_provider_results(string status, PaymentVerification expected)
    {
        var handler = new Handler(Link(status: status));
        var service = new BeamPaymentService(Config(), new HttpClient(handler));
        Assert.Equal(expected, await service.GetPaymentStateAsync("link_123", "ABC1234", 250, Checkout));
        handler.Response = Link(status: status, amount: 100);
        Assert.Equal(PaymentVerification.Unknown, await service.GetPaymentStateAsync("link_123", "ABC1234", 250, Checkout));
    }

    [Fact]
    public void Checkout_amounts_are_integer_satang_without_rounding_customer_totals()
    {
        Assert.Equal(12550, BeamPaymentService.ToSatang(125.50m));
        Assert.Throws<ArgumentException>(() => BeamPaymentService.ToSatang(1.999m));
        Assert.Throws<ArgumentException>(() => BeamPaymentService.ToSatang(-1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/relative")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://public.example")]
    [InlineData("https://example.test/?redirect=bad")]
    public void Invalid_frontend_configuration_fails_closed(string url) =>
        Assert.Throws<InvalidOperationException>(() => BeamPaymentService.BuildReturnUrl(url, "ABC1234"));

    [Fact]
    public void Local_development_return_url_is_supported() =>
        Assert.Equal("http://localhost:3000/confirm?refCode=ABC1234", BeamPaymentService.BuildReturnUrl("http://localhost:3000", "ABC1234"));

    [Fact]
    public async Task Only_paid_matching_merchant_reference_currency_amount_and_checkout_are_verified()
    {
        var handler = new Handler(Link());
        var service = new BeamPaymentService(Config(), new HttpClient(handler));
        Assert.True(await service.VerifyPaymentAsync("link_123", "ABC1234", 250, Checkout));
        Assert.Equal("https://playground.api.beamcheckout.com/api/v1/payment-links/link_123", handler.Url);
        foreach (var mismatch in new[] { Link(status: "ACTIVE"), Link(amount: 24999), Link(currency: "USD"), Link(reference: "XYZ9876"), Link(merchant: "other"), Link(url: Checkout + "other"), Link(id: "other") })
        {
            handler.Response = mismatch;
            Assert.False(await service.VerifyPaymentAsync("link_123", "ABC1234", 250, Checkout));
        }
        Assert.False(await service.VerifyPaymentAsync("other", "ABC1234", 250, Checkout));
    }

    [Fact]
    public async Task Beam_outage_is_not_treated_as_a_paid_result()
    {
        var service = new BeamPaymentService(Config(), new HttpClient(new Handler("error") { Status = HttpStatusCode.ServiceUnavailable }));
        await Assert.ThrowsAsync<HttpRequestException>(() => service.VerifyPaymentAsync("link_123", "ABC1234", 250, Checkout));
    }

    [Fact]
    public void Signatures_use_raw_body_base64_key_and_constant_time_validation()
    {
        var body = Encoding.UTF8.GetBytes("{\"status\":\"PAID\"}");
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var signature = Sign(body, key);
        Assert.True(BeamWebhookSignature.IsValid(body, signature, key));
        Assert.False(BeamWebhookSignature.IsValid(Encoding.UTF8.GetBytes("{ \"status\":\"PAID\"}"), signature, key));
        Assert.False(BeamWebhookSignature.IsValid(body, "invalid", key));
        Assert.False(BeamWebhookSignature.IsValid(body, signature, null));
        Assert.False(BeamWebhookSignature.IsValid(body, signature, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
    }

    [Fact]
    public async Task Webhook_rejects_unsigned_delivery_and_only_acknowledges_successful_confirmation()
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var body = Encoding.UTF8.GetBytes(Link());
        var bookings = new Bookings();
        var controller = Controller(bookings, key, body);
        Assert.IsType<UnauthorizedResult>(await controller.BeamWebhook());
        Assert.Equal(0, bookings.ConfirmCalls);
        controller = Controller(bookings, key, body, Sign(body, key));
        Assert.IsType<OkResult>(await controller.BeamWebhook());
        Assert.Equal(1, bookings.ConfirmCalls);
        bookings.Confirmed = false;
        controller = Controller(bookings, key, body, Sign(body, key));
        Assert.IsType<ConflictResult>(await controller.BeamWebhook());
        bookings.Found = false;
        controller = Controller(bookings, key, body, Sign(body, key));
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(await controller.BeamWebhook()).StatusCode);
    }

    [Fact]
    public async Task Return_status_reconciles_the_stored_link_and_reloads_the_confirmed_booking()
    {
        var bookings = new Bookings();
        var controller = Controller(bookings, "", []);
        var result = Assert.IsType<OkObjectResult>(await controller.Status(new() { ReferenceCode = "ABC1234" }));
        Assert.Equal("Confirmed", Assert.IsType<BookingDto>(result.Value).Status);
        Assert.Equal(1, bookings.ConfirmCalls);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl);
        Assert.IsType<BadRequestResult>(await controller.Status(new() { ReferenceCode = "bad" }));
        bookings.Found = false;
        Assert.IsType<NotFoundResult>(await controller.Status(new() { ReferenceCode = "ABC1234" }));
    }

    private static PaymentController Controller(Bookings bookings, string key, byte[] body, string? signature = null)
    {
        var controller = new PaymentController(null!, bookings, Config(secret: key));
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(body);
        context.Request.Headers["X-Beam-Event"] = "payment_link.paid";
        if (signature != null) context.Request.Headers["X-Beam-Signature"] = signature;
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }
    private static string Sign(byte[] body, string key) => Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(key), body));
    private sealed class Handler(string response) : HttpMessageHandler
    {
        public string Response = response;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string? Body, Url, AuthScheme;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Url = request.RequestUri!.ToString(); AuthScheme = request.Headers.Authorization?.Scheme;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(token);
            return new(Status) { Content = new StringContent(Response) };
        }
    }
    private sealed class Bookings : IBookingService
    {
        public Task<BookingDto?> ConfirmCashAsync(int id, int actor) => throw new NotSupportedException();
        public Task<bool> CanManageBookingAsync(int id, int actor) => throw new NotSupportedException();
        public int ConfirmCalls;
        public bool Confirmed = true, Found = true;
        public Task<BookingDto?> GetBookingByReferenceCodeAsync(string reference) => Task.FromResult<BookingDto?>(Found ? new() { Id = 1, ReferenceCode = "ABC1234", PaymentIntentClientSecret = Checkout, Status = ConfirmCalls > 0 && Confirmed ? "Confirmed" : "Waiting for Payment" } : null);
        public Task<bool> ConfirmPaymentAsync(string id, int booking, string reference) { ConfirmCalls++; Assert.Equal("link_123", id); return Task.FromResult(Confirmed); }
        public Task<IEnumerable<BookingDto>> GetAllBookingsAsync() => throw new NotSupportedException();
        public Task<BookingDto?> GetBookingByIdAsync(int id) => throw new NotSupportedException();
        public Task<CreateBookingResponse> CreateBookingAsync(CreateBookingDto dto) => throw new NotSupportedException();
        public Task<bool> UpdateBookingAsync(int id, BookingDto dto) => throw new NotSupportedException();
        public Task<bool> DeleteBookingAsync(int id) => throw new NotSupportedException();
        public Task<IEnumerable<BookingDto>> GetBookingsByTripIdAsync(int id) => throw new NotSupportedException();
        public Task<IEnumerable<BookingDto>> GetBookingsForUserAsync(int id, string email) => throw new NotSupportedException();
    }
}
