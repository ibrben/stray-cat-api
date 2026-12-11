using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Settings;

namespace StrayCat.API.Controllers;

[ApiController]
[Route("api/internal/bookings/expire-overdue")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BookingExpirationController(
    IBookingExpirationService expiration,
    IOptions<BookingPaymentSettings> options,
    ILogger<BookingExpirationController> logger) : ControllerBase
{
    // GET retained for the requested HTTP trigger; POST is available for manual clients.
    [HttpGet]
    [HttpPost]
    public async Task<IActionResult> Run(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var expected = options.Value.ManualTriggerToken;
        var supplied = Request.Headers["X-Cron-Token"];
        if (string.IsNullOrWhiteSpace(expected)) return StatusCode(503, new { message = "Manual cleanup is not configured." });
        if (supplied.Count != 1 || supplied[0] is not { Length: > 0 and <= 4096 } token ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(token))))
            return Unauthorized();
        try
        {
            var result = await expiration.RunAsync(cancellationToken);
            return result.Failed > 0 ? StatusCode(503, result) : Ok(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError("Manual booking expiration failed ({FailureType})", ex.GetType().Name);
            return StatusCode(503, new { message = "Cleanup is temporarily unavailable. Retrying is safe." });
        }
    }
}
