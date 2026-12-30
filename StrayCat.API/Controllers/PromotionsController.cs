using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StrayCat.Application.DTOs;
using StrayCat.Application.Services;
using StrayCat.Infrastructure.Data;

namespace StrayCat.API.Controllers;

[ApiController]
[Route("api/promotions")]
[Authorize]
public class PromotionsController(PromotionService promotions, CheckoutPricingService pricing, StrayCatDbContext db) : ControllerBase
{
    private int Actor => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new UnauthorizedAccessException();

    private async Task<IActionResult> Execute(Func<Task<IActionResult>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try { return await action(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet]
    public Task<IActionResult> List(CancellationToken ct) => Execute(async () => Ok(await promotions.ListAsync(Actor, ct)));

    [HttpGet("{id:int}")]
    public Task<IActionResult> Get(int id, CancellationToken ct) => Execute(async () => Ok(await promotions.GetAsync(id, Actor, ct)));

    [HttpPost]
    public Task<IActionResult> Create(PromotionWriteDto request, CancellationToken ct) => Execute(async () =>
    {
        var result = await promotions.SaveAsync(null, request, Actor, ct);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    });

    [HttpPut("{id:int}")]
    public Task<IActionResult> Update(int id, PromotionWriteDto request, CancellationToken ct) => Execute(async () => Ok(await promotions.SaveAsync(id, request, Actor, ct)));

    [HttpDelete("{id:int}")]
    public Task<IActionResult> Archive(int id, CancellationToken ct) => Execute(async () => { await promotions.ArchiveAsync(id, Actor, ct); return NoContent(); });

    [HttpPut("/api/trips/{tripId:int}/promotions/{promotionId:int}")]
    public Task<IActionResult> Assign(int tripId, int promotionId, CancellationToken ct) => Execute(async () =>
    { await promotions.AssignAsync(tripId, promotionId, Actor, false, ct); return NoContent(); });

    [HttpDelete("/api/trips/{tripId:int}/promotions/{promotionId:int}")]
    public Task<IActionResult> Detach(int tripId, int promotionId, CancellationToken ct) => Execute(async () =>
    { await promotions.AssignAsync(tripId, promotionId, Actor, true, ct); return NoContent(); });

    [HttpPut("/api/trips/{tripId:int}/payment-methods")]
    public Task<IActionResult> SetMethods(int tripId, TripPaymentMethodsDto request, CancellationToken ct) => Execute(async () =>
    { await promotions.SetTripMethodsAsync(tripId, request.PaymentMethodCodes, Actor, ct); return NoContent(); });

    [AllowAnonymous]
    [HttpGet("/api/payment-methods")]
    public Task<IActionResult> Catalog(CancellationToken ct) => Execute(async () => Ok(await db.PaymentMethods.AsNoTracking().OrderBy(m => m.Code).ToListAsync(ct)));

    [AllowAnonymous]
    [HttpGet("/api/trips/{tripId:int}/promotions")]
    public Task<IActionResult> Offers(int tripId, [FromQuery] int? tripDateId, [FromQuery] int guestCount = 1, CancellationToken ct = default)
        => Execute(async () => Ok(await promotions.OffersAsync(tripId, tripDateId, guestCount, ct)));

    [AllowAnonymous]
    [HttpPost("/api/bookings/quote")]
    public Task<IActionResult> Quote(CheckoutQuoteRequest request, CancellationToken ct) => Execute(async () => Ok(await pricing.QuoteAsync(request, ct)));
}
