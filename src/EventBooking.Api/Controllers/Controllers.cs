using System.ComponentModel.DataAnnotations;
using EventBooking.Api.Security;
using EventBooking.Application.DTOs;
using EventBooking.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EventBooking.Api.Controllers;

// Controllers are thin on purpose: read the request, call ONE service method, return the result.
// All rules live in the Domain and Application layers; errors become HTTP codes in GlobalExceptionHandler.

[ApiController]
[Route("api/health")]
public sealed class HealthController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok(new { status = "healthy" });
}

[ApiController]
[Route("api/auth")]
[EnableRateLimiting(RateLimitPolicies.Auth)] // slows down password guessing
public sealed class AuthController(AuthService auth) : ControllerBase
{
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await auth.RegisterAsync(request, ct));

    [HttpPost("login")]
    public Task<AuthResponse> Login(LoginRequest request, CancellationToken ct) => auth.LoginAsync(request, ct);
}

/// <summary>Public catalogue - no login needed.</summary>
[ApiController]
[Route("api/events")]
[AllowAnonymous]
public sealed class EventsController(CatalogService catalog) : ControllerBase
{
    /// <summary>Upcoming published events. ?search=afrobeats&amp;city=Lagos&amp;page=1</summary>
    [HttpGet]
    public Task<PagedResult<EventSummaryResponse>> Search(CancellationToken ct,
        [FromQuery] string? search = null, [FromQuery] string? city = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 12) =>
        catalog.SearchAsync(search, city, page, pageSize, ct);

    [HttpGet("{id:guid}")]
    public Task<EventResponse> Get(Guid id, CancellationToken ct) => catalog.GetAsync(id, ct);

    /// <summary>Every seat with its status (Available / Held / Sold) - for the seat picker.</summary>
    [HttpGet("{id:guid}/seats")]
    public Task<SeatMapResponse> Seats(Guid id, CancellationToken ct) => catalog.GetSeatMapAsync(id, ct);
}

/// <summary>Event management. The policy lets in Organizer and Admin tokens only.</summary>
[ApiController]
[Route("api/organizer/events")]
[Authorize(Policy = AuthPolicies.Organizer)]
public sealed class OrganizerController(OrganizerService organizer) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<EventSummaryResponse>> Mine(CancellationToken ct) => organizer.ListMineAsync(ct);

    [HttpPost]
    public async Task<ActionResult<EventResponse>> Create(EventDetailsRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await organizer.CreateAsync(request, ct));

    [HttpPut("{id:guid}")]
    public Task<EventResponse> Update(Guid id, EventDetailsRequest request, CancellationToken ct) =>
        organizer.UpdateAsync(id, request, ct);

    [HttpPost("{id:guid}/tiers")]
    public Task<EventResponse> AddTier(Guid id, AddTierRequest request, CancellationToken ct) =>
        organizer.AddTierAsync(id, request, ct);

    [HttpDelete("{id:guid}/tiers/{tierId:guid}")]
    public Task<EventResponse> RemoveTier(Guid id, Guid tierId, CancellationToken ct) =>
        organizer.RemoveTierAsync(id, tierId, ct);

    /// <summary>Reserved events: { "tierId": "...", "fromRow": "A", "toRow": "E", "seatsPerRow": 20 }</summary>
    [HttpPost("{id:guid}/seat-sections")]
    public Task<SeatMapResponse> AddSeats(Guid id, AddSeatSectionRequest request, CancellationToken ct) =>
        organizer.AddSeatSectionAsync(id, request, ct);

    [HttpPost("{id:guid}/publish")]
    public Task<EventResponse> Publish(Guid id, CancellationToken ct) => organizer.PublishAsync(id, ct);

    /// <summary>Cancels the event and refunds every paid order.</summary>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) =>
        Ok(new { message = await organizer.CancelAsync(id, ct) });

    [HttpGet("{id:guid}/dashboard")]
    public Task<EventDashboardResponse> Dashboard(Guid id, CancellationToken ct) => organizer.GetDashboardAsync(id, ct);

    [HttpGet("{id:guid}/attendees")]
    public Task<PagedResult<AttendeeResponse>> Attendees(Guid id, CancellationToken ct,
        [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 50) =>
        organizer.GetAttendeesAsync(id, search, page, pageSize, ct);

    /// <summary>Scan at the door: { "code": "EVT-7KQ2-M9XD-4HCF-PZ1B" }. Always 200; "admitted" says yes/no.</summary>
    [HttpPost("{id:guid}/check-in")]
    public Task<CheckInResponse> CheckIn(Guid id, CheckInRequest request, CancellationToken ct) =>
        organizer.CheckInAsync(id, request.Code, ct);
}

[ApiController]
[Route("api/orders")]
[Authorize]
public sealed class OrdersController(OrderService orders) : ControllerBase
{
    /// <summary>Holds the tickets for 10 minutes. Send an Idempotency-Key so a double-click holds once.</summary>
    [HttpPost]
    public async Task<ActionResult<OrderResponse>> Create(
        CreateOrderRequest request,
        [FromHeader(Name = "Idempotency-Key"), Required, StringLength(100)] string idempotencyKey,
        CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await orders.CreateAsync(request, idempotencyKey, ct));

    [HttpGet]
    public Task<IReadOnlyList<OrderSummaryResponse>> Mine(CancellationToken ct) => orders.ListMineAsync(ct);

    [HttpGet("{id:guid}")]
    public Task<OrderResponse> Get(Guid id, CancellationToken ct) => orders.GetAsync(id, ct);

    /// <summary>Returns the checkout URL to send the buyer to.</summary>
    [HttpPost("{id:guid}/pay")]
    public Task<PaymentStartResponse> Pay(Guid id, StartPaymentRequest request, CancellationToken ct) =>
        orders.StartPaymentAsync(id, request.CallbackUrl, ct);

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        await orders.CancelAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/refund")]
    public Task<OrderResponse> Refund(Guid id, CancellationToken ct) => orders.RefundAsync(id, ct);
}

[ApiController]
[Route("api/tickets")]
[Authorize]
public sealed class TicketsController(TicketService tickets) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<TicketResponse>> Mine(CancellationToken ct) => tickets.ListMineAsync(ct);

    /// <summary>The ticket's QR code as a PNG image.</summary>
    [HttpGet("{id:guid}/qr")]
    public async Task<IActionResult> Qr(Guid id, CancellationToken ct) =>
        File(await tickets.GetQrPngAsync(id, ct), "image/png");
}

[ApiController]
[Authorize]
public sealed class WaitlistController(WaitlistService waitlist) : ControllerBase
{
    [HttpPost("api/events/{eventId:guid}/waitlist")]
    public async Task<ActionResult<WaitlistEntryResponse>> Join(Guid eventId, JoinWaitlistRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await waitlist.JoinAsync(eventId, request, ct));

    [HttpGet("api/waitlist")]
    public Task<IReadOnlyList<WaitlistEntryResponse>> Mine(CancellationToken ct) => waitlist.ListMineAsync(ct);

    [HttpDelete("api/waitlist/{id:guid}")]
    public async Task<IActionResult> Leave(Guid id, CancellationToken ct)
    {
        await waitlist.LeaveAsync(id, ct);
        return NoContent();
    }
}
