using Microsoft.AspNetCore.Mvc;
using StrayCat.Application.Interfaces;
using StrayCat.Application.DTOs;
using StrayCat.Application.Services;
using StrayCat.Application.Common;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrayCat.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PaymentController : ControllerBase
{
    private readonly IPaymentService _paymentService;
    private readonly IBookingService _bookingService;

    private readonly IConfiguration _configuration;

    public PaymentController(IPaymentService paymentService, IBookingService bookingService, IConfiguration configuration)
    {
        _paymentService = paymentService;
        _bookingService = bookingService;
        _configuration = configuration;
    }

    // Hosted checkout does not use the old Stripe intent endpoint.
    [HttpPost("payment-intent")]
    public IActionResult CreatePaymentIntent() => StatusCode(410, new { message = "Use the booking checkout endpoint." });

    [HttpPost("status")]
    public async Task<IActionResult> Status([FromBody] BookingPaymentStatusRequest request)
    {
        if (!Regex.IsMatch(request.ReferenceCode ?? "", "^[A-Za-z0-9]{7}$")) return BadRequest();
        var booking = await _bookingService.GetBookingByReferenceCodeAsync(request.ReferenceCode!);
        if (booking == null) return NotFound();
        if (booking.Status == BookingStatus.WaitingForPayment || (booking.PaymentMethod == "Cash" && !booking.PaymentReviewRequired) || booking.Status == BookingStatus.Cancelled)
        {
            var id = BeamPaymentService.PaymentLinkId(booking.PaymentIntentClientSecret);
            if (id != null)
            {
                try { await _bookingService.ConfirmPaymentAsync(id, booking.Id, booking.ReferenceCode); }
                catch (TaskCanceledException) { return StatusCode(503); }
                catch (HttpRequestException) { return StatusCode(503, new { message = "Payment verification is temporarily unavailable. Please retry." }); }
                catch (JsonException) { return StatusCode(503); }
                booking = await _bookingService.GetBookingByReferenceCodeAsync(request.ReferenceCode!);
            }
        }
        Response.Headers.CacheControl = "no-store";
        return Ok(booking);
    }

    [HttpPost("beam/webhook")]
    [RequestSizeLimit(262144)]
    public async Task<IActionResult> BeamWebhook()
    {
        var key = _configuration["Payment:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(key)) return StatusCode(503);
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, HttpContext.RequestAborted);
        var body = buffer.ToArray();
        if (!BeamWebhookSignature.IsValid(body, Request.Headers["X-Beam-Signature"].ToString(), key)) return Unauthorized();
        if (Request.Headers["X-Beam-Event"] != "payment_link.paid") return Ok();
        BeamPaymentLinkDto? link;
        try { link = JsonSerializer.Deserialize<BeamPaymentLinkDto>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return BadRequest(); }
        if (link == null || link.Status != "PAID" || link.Order == null ||
            !Regex.IsMatch(link.Order.ReferenceId ?? "", "^[A-Za-z0-9]{7}$") ||
            !Regex.IsMatch(link.PaymentLinkId ?? "", "^[A-Za-z0-9_-]{1,100}$")) return BadRequest();
        var booking = await _bookingService.GetBookingByReferenceCodeAsync(link.Order.ReferenceId!);
        // The link can be paid before the booking transaction commits. Ask Beam to retry.
        if (booking == null) return StatusCode(503);
        try
        {
            return await _bookingService.ConfirmPaymentAsync(link.PaymentLinkId!, booking.Id, booking.ReferenceCode)
                ? Ok() : Conflict();
        }
        catch (TaskCanceledException) { return StatusCode(503); }
        catch (HttpRequestException) { return StatusCode(503); }
        catch (JsonException) { return StatusCode(503); }
    }

    [HttpPost("confirm-payment")]
    public async Task<IActionResult> ConfirmPayment([FromBody] PaymentConfirmationRequest request)
    {
        try
        {
            var result = await _bookingService.ConfirmPaymentAsync(request.ConfirmationId, request.BookingId, request.ReferenceCode);
            
            if (result)
            {
                return Ok(new { message = "Payment confirmed successfully" });
            }
            else
            {
                return BadRequest(new { message = "Failed to confirm payment" });
            }
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { message = $"Failed to confirm payment: {ex.Message}" });
        }
    }
}

public sealed class BookingPaymentStatusRequest
{
    public string? ReferenceCode { get; set; }
}
