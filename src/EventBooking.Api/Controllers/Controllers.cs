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
public sealed class AuthController(AuthService auth, IConfiguration configuration) : ControllerBase
{
    /// <summary>For the login page: is "Sign in with Google" available, and with which client ID.</summary>
    [HttpGet("config")]
    [DisableRateLimiting]
    public AuthConfigResponse Config() => auth.GetConfig();

    [HttpPost("google")]
    public Task<AuthResponse> Google(GoogleLoginRequest request, CancellationToken ct) => auth.GoogleAsync(request.IdToken, ct);

    /// <summary>Always 200 with the same message, whether or not the account exists.</summary>
    [HttpPost("forgot-password")]
    public Task<MessageResponse> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct)
    {
        var web = (configuration["WebApp:BaseUrl"] ?? "https://bash-event.netlify.app/").TrimEnd('/');
        return auth.ForgotPasswordAsync(request.Email, $"{web}/reset-password", ct);
    }

    [HttpPost("reset-password")]
    public Task<AuthResponse> ResetPassword(ResetPasswordRequest request, CancellationToken ct) =>
        auth.ResetPasswordAsync(request.Token, request.Password, ct);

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
    /// <summary>Upcoming published events. ?search=afrobeats&amp;city=Lagos&amp;category=Music&amp;when=week&amp;page=1</summary>
    [HttpGet]
    public Task<PagedResult<EventSummaryResponse>> Search(CancellationToken ct,
        [FromQuery] string? search = null, [FromQuery] string? city = null,
        [FromQuery] string? category = null, [FromQuery] string? when = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 12) =>
        catalog.SearchAsync(search, city, page, pageSize, ct, category, when);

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

    /// <summary>Draft seat-map event: drop the seat map and sell ticket counts instead.</summary>
    [HttpPost("{id:guid}/switch-to-ticket-counts")]
    public Task<EventResponse> SwitchToTicketCounts(Guid id, CancellationToken ct) =>
        organizer.SwitchToTicketCountsAsync(id, ct);

    /// <summary>Rename a tier, change its price (before anyone buys) or how many tickets it has.</summary>
    [HttpPut("{id:guid}/tiers/{tierId:guid}")]
    public Task<EventResponse> UpdateTier(Guid id, Guid tierId, UpdateTierRequest request, CancellationToken ct) =>
        organizer.UpdateTierAsync(id, tierId, request, ct);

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
    // ---- Door team: scanner links for helpers ----
    [HttpGet("{id:guid}/door-links")]
    public Task<IReadOnlyList<ScannerLinkResponse>> DoorLinks(Guid id, [FromServices] ScannerService scanner, CancellationToken ct) =>
        scanner.ListAsync(id, ct);

    [HttpPost("{id:guid}/door-links")]
    public Task<ScannerLinkCreatedResponse> CreateDoorLink(Guid id, CreateScannerLinkRequest request, [FromServices] ScannerService scanner, CancellationToken ct) =>
        scanner.CreateAsync(id, request, ct);

    [HttpDelete("{id:guid}/door-links/{linkId:guid}")]
    public Task<ScannerLinkResponse> RevokeDoorLink(Guid id, Guid linkId, [FromServices] ScannerService scanner, CancellationToken ct) =>
        scanner.RevokeAsync(id, linkId, ct);

    [HttpPost("{id:guid}/check-in")]
    public Task<CheckInResponse> CheckIn(Guid id, CheckInRequest request, CancellationToken ct) =>
        organizer.CheckInAsync(id, request.Code, ct);
}

[ApiController]
[Route("api/orders")]
[Authorize]
public sealed class OrdersController(OrderService orders, SquadService squads) : ControllerBase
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

    /// <summary>Squad tickets: share this checkout so each friend pays their own ticket.</summary>
    [HttpPost("{id:guid}/squad")]
    public Task<OrderResponse> StartSquad(Guid id, CancellationToken ct) => squads.StartAsync(id, ct);
}

/// <summary>"Go together, pay separately": the squad link friends open.</summary>
[ApiController]
[Route("api/squads")]
[Authorize]
public sealed class SquadsController(SquadService squads) : ControllerBase
{
    /// <summary>Who's in and how many shares are open. Anyone with the link can look (first names only).</summary>
    [HttpGet("{code}")]
    [AllowAnonymous]
    public Task<SquadResponse> Get([StringLength(20)] string code, CancellationToken ct) => squads.GetAsync(code, ct);

    /// <summary>Claims one share: a Pending order for one ticket, in my name, held until the squad's deadline.</summary>
    [HttpPost("{code}/join")]
    public Task<OrderResponse> Join([StringLength(20)] string code, CancellationToken ct) => squads.JoinAsync(code, ct);

    /// <summary>The squad's group chat with join/payment updates. ?after=... for new items only.</summary>
    [HttpGet("{code}/chat")]
    public Task<SquadChatResponse> Chat([StringLength(20)] string code, CancellationToken ct, [FromQuery] DateTime? after = null) =>
        squads.GetChatAsync(code, after is { } a ? DateTime.SpecifyKind(a.ToUniversalTime(), DateTimeKind.Utc) : null, ct);

    [HttpPost("{code}/chat")]
    public Task<SquadChatItem> PostChat([StringLength(20)] string code, PostMessageRequest request, CancellationToken ct) =>
        squads.PostChatAsync(code, request.Body, ct);
}

/// <summary>Fair resale: face value only, waitlist first.</summary>
[ApiController]
[Authorize]
public sealed class ResaleController(ResaleService resale) : ControllerBase
{
    [HttpPost("api/tickets/{id:guid}/resale")]
    public Task<ResaleActionResponse> List(Guid id, CancellationToken ct) => resale.ListAsync(id, ct);

    [HttpDelete("api/tickets/{id:guid}/resale")]
    public Task<ResaleActionResponse> Unlist(Guid id, CancellationToken ct) => resale.UnlistAsync(id, ct);

    /// <summary>Holds the oldest listing in this tier for 10 minutes. Send an Idempotency-Key.</summary>
    [HttpPost("api/events/{eventId:guid}/resale/{tierId:guid}")]
    public async Task<ActionResult<OrderResponse>> Buy(Guid eventId, Guid tierId,
        [FromHeader(Name = "Idempotency-Key"), Required, StringLength(100)] string idempotencyKey, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await resale.BuyAsync(eventId, tierId, idempotencyKey, ct));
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

    /// <summary>Put a guest's name on this ticket (empty clears it).</summary>
    [HttpPut("{id:guid}/name")]
    public Task<TicketResponse> SetName(Guid id, SetGuestNameRequest request, CancellationToken ct) =>
        tickets.SetGuestNameAsync(id, request, ct);

    /// <summary>Make a "send to a friend" link for this ticket (replaces any older link).</summary>
    [HttpPost("{id:guid}/share")]
    public Task<TicketShareResponse> Share(Guid id, CancellationToken ct) => tickets.ShareAsync(id, ct);

    [HttpDelete("{id:guid}/share")]
    public async Task<IActionResult> CancelShare(Guid id, CancellationToken ct)
    {
        await tickets.CancelShareAsync(id, ct);
        return NoContent();
    }

    /// <summary>A "Save to Google Wallet" link for this ticket.</summary>
    [HttpGet("{id:guid}/google-wallet")]
    public Task<WalletLinkResponse> GoogleWallet(Guid id, CancellationToken ct) => tickets.GetGoogleWalletLinkAsync(id, ct);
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

/// <summary>Event communities: follow (no ticket needed) and chat. Shared by every edition of the event.</summary>
[ApiController]
[Route("api/events/{eventId:guid}/community")]
[Authorize]
public sealed class CommunityController(CommunityService community) : ControllerBase
{
    /// <summary>Followers, members and - for members - the latest messages. ?after=2026-12-31T10:00:00Z for new ones only.</summary>
    [HttpGet]
    [AllowAnonymous]
    public Task<CommunityResponse> Get(Guid eventId, CancellationToken ct, [FromQuery] DateTime? after = null) =>
        community.GetAsync(eventId, after is { } a ? DateTime.SpecifyKind(a.ToUniversalTime(), DateTimeKind.Utc) : null, ct);

    [HttpPost("follow")]
    public Task<CommunityResponse> Follow(Guid eventId, CancellationToken ct) => community.FollowAsync(eventId, ct);

    [HttpDelete("follow")]
    public Task<CommunityResponse> Unfollow(Guid eventId, CancellationToken ct) => community.UnfollowAsync(eventId, ct);

    [HttpPost("messages")]
    public Task<ChatMessageResponse> Post(Guid eventId, PostMessageRequest request, CancellationToken ct) =>
        community.PostAsync(eventId, request.Body, ct);

    [HttpDelete("messages/{messageId:guid}")]
    public async Task<IActionResult> Delete(Guid eventId, Guid messageId, CancellationToken ct)
    {
        await community.DeleteMessageAsync(eventId, messageId, ct);
        return NoContent();
    }
}

/// <summary>Public extras for an event page: photos and "add to calendar".</summary>
[ApiController]
[Route("api/events/{eventId:guid}")]
[AllowAnonymous]
public sealed class EventExtrasController(HostToolsService host, CatalogService catalog, IConfiguration configuration) : ControllerBase
{
    [HttpGet("photos/{photoId:guid}")]
    public async Task<IActionResult> Photo(Guid eventId, Guid photoId, CancellationToken ct)
    {
        var photo = await host.GetPhotoAsync(eventId, photoId, ct);
        Response.Headers.CacheControl = "public, max-age=86400"; // a photo never changes (a new upload gets a new ID)
        return File(photo.Data, photo.ContentType);
    }

    [HttpGet("calendar.ics")]
    public async Task<IActionResult> Calendar(Guid eventId, CancellationToken ct)
    {
        var web = (configuration["WebApp:BaseUrl"] ?? "https://bash-event.netlify.app/").TrimEnd('/');
        var ics = await catalog.GetCalendarFileAsync(eventId, $"{web}/events/{eventId}", ct);
        return File(System.Text.Encoding.UTF8.GetBytes(ics), "text/calendar", $"event-{eventId:N}.ics");
    }
}

/// <summary>Organizer extras: photos, next edition, complimentary tickets, referrals, Partner API keys.</summary>
[ApiController]
[Route("api/organizer")]
[Authorize(Policy = AuthPolicies.Organizer)]
public sealed class HostToolsController(HostToolsService host) : ControllerBase
{
    /// <summary>multipart/form-data with one "file" (JPEG, PNG or WebP, max 2 MB). Returns the photo IDs in order.</summary>
    [HttpPost("events/{id:guid}/photos")]
    [RequestSizeLimit(3 * 1024 * 1024)]
    public async Task<IReadOnlyList<Guid>> AddPhoto(Guid id, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            throw new Domain.Common.DomainException("Choose a photo to upload.");
        if (file.Length > Domain.Community.EventPhoto.MaxBytes)
            throw new Domain.Common.DomainException("Photos can be at most 2 MB. Try a smaller or compressed image.");

        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        return await host.AddPhotoAsync(id, buffer.ToArray(), ct);
    }

    [HttpDelete("events/{id:guid}/photos/{photoId:guid}")]
    public Task<IReadOnlyList<Guid>> RemovePhoto(Guid id, Guid photoId, CancellationToken ct) =>
        host.RemovePhotoAsync(id, photoId, ct);

    /// <summary>Runs the event again: a new draft in the same series (followers and chat carry over).</summary>
    [HttpPost("events/{id:guid}/next-edition")]
    public async Task<ActionResult<EventResponse>> NextEdition(Guid id, NextEditionRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await host.CreateNextEditionAsync(id, request, ct));

    /// <summary>Free tickets for a creator, journalist or partner (they need a Bash Event account).</summary>
    [HttpPost("events/{id:guid}/complimentary")]
    public Task<ComplimentaryResponse> Complimentary(Guid id, ComplimentaryRequest request, CancellationToken ct) =>
        host.GiveComplimentaryAsync(id, request, ct);

    [HttpGet("referrals")]
    public Task<ReferralSummaryResponse> Referrals(CancellationToken ct) => host.GetReferralsAsync(ct);

    [HttpGet("api-keys")]
    public Task<IReadOnlyList<ApiKeyResponse>> ApiKeys(CancellationToken ct) => host.ListApiKeysAsync(ct);

    /// <summary>The secret is in the response ONCE.</summary>
    [HttpPost("api-keys")]
    public async Task<ActionResult<CreatedApiKeyResponse>> CreateApiKey(CreateApiKeyRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await host.CreateApiKeyAsync(request.Name, ct));

    [HttpDelete("api-keys/{keyId:guid}")]
    public async Task<IActionResult> RevokeApiKey(Guid keyId, CancellationToken ct)
    {
        await host.RevokeApiKeyAsync(keyId, ct);
        return NoContent();
    }
}

/// <summary>
/// Partner API v1 - read-only, for websites that list an organizer's events.
/// Send the key as "X-Api-Key: be_..." (or "Authorization: Bearer be_...").
/// </summary>
[ApiController]
[Route("api/partner/v1")]
[AllowAnonymous] // authenticated by API key below, not by a user token
[EnableRateLimiting(RateLimitPolicies.Partner)]
public sealed class PartnerController(PartnerService partner) : ControllerBase
{
    [HttpGet("events")]
    public async Task<IReadOnlyList<EventSummaryResponse>> Events(CancellationToken ct) =>
        await partner.ListEventsAsync(await OrganizerAsync(ct), ct);

    [HttpGet("events/{id:guid}")]
    public async Task<PartnerEventResponse> Event(Guid id, CancellationToken ct) =>
        await partner.GetEventAsync(await OrganizerAsync(ct), id, ct);

    [HttpGet("events/{id:guid}/sales")]
    public async Task<EventDashboardResponse> Sales(Guid id, CancellationToken ct) =>
        await partner.GetSalesAsync(await OrganizerAsync(ct), id, ct);

    private Task<Guid> OrganizerAsync(CancellationToken ct)
    {
        string? key = Request.Headers["X-Api-Key"];
        if (string.IsNullOrWhiteSpace(key))
        {
            var auth = Request.Headers.Authorization.ToString();
            if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                key = auth["Bearer ".Length..].Trim();
        }
        return partner.AuthenticateAsync(key, ct);
    }
}

/// <summary>The admin backend. Only tokens with role "Admin" get in (and AdminService checks again).</summary>
[ApiController]
[Route("api/admin")]
[Authorize(Policy = AuthPolicies.Admin)]
public sealed class AdminController(AdminService admin) : ControllerBase
{
    // ---- Activity feed: every important change users make ----
    [HttpGet("activity")]
    public Task<PagedResult<AdminActivityResponse>> Activity([FromQuery, StringLength(12)] string? area,
        [FromQuery, StringLength(100)] string? search, [FromQuery] bool important = false, [FromQuery] int page = 1,
        CancellationToken ct = default) => admin.GetActivityAsync(area, search, important, page, ct);

    [HttpGet("activity/unseen")]
    public Task<UnseenCountResponse> UnseenActivity(CancellationToken ct) => admin.CountUnseenActivityAsync(ct);

    [HttpPost("activity/seen")]
    public async Task<IActionResult> ActivitySeen(CancellationToken ct)
    {
        await admin.MarkActivitySeenAsync(ct);
        return NoContent();
    }

    [HttpGet("overview")]
    public Task<AdminOverviewResponse> Overview(CancellationToken ct) => admin.GetOverviewAsync(ct);

    /// <summary>?search=ada&amp;filter=admins|suspended|google&amp;page=1</summary>
    [HttpGet("users")]
    public Task<PagedResult<AdminUserResponse>> Users(CancellationToken ct,
        [FromQuery] string? search = null, [FromQuery] string? filter = null, [FromQuery] int page = 1) =>
        admin.SearchUsersAsync(search, filter, page, ct);

    [HttpGet("users/{id:guid}")]
    public Task<AdminUserDetailResponse> GetUser(Guid id, CancellationToken ct) => admin.GetUserAsync(id, ct);

    /// <summary>{ "value": true } gives admin access, false takes it away. They must log in again.</summary>
    [HttpPut("users/{id:guid}/admin")]
    public Task<AdminUserResponse> SetAdmin(Guid id, SetFlagRequest request, CancellationToken ct) =>
        admin.SetAdminAsync(id, request.Value, ct);

    [HttpPut("users/{id:guid}/suspended")]
    public Task<AdminUserResponse> SetSuspended(Guid id, SetFlagRequest request, CancellationToken ct) =>
        admin.SetSuspendedAsync(id, request.Value, ct);

    /// <summary>?search=&amp;status=Draft|Published|Cancelled|Featured&amp;page=1</summary>
    [HttpGet("events")]
    public Task<PagedResult<AdminEventResponse>> Events(CancellationToken ct,
        [FromQuery] string? search = null, [FromQuery] string? status = null, [FromQuery] int page = 1) =>
        admin.SearchEventsAsync(search, status, page, ct);

    [HttpPut("events/{id:guid}/featured")]
    public async Task<IActionResult> SetFeatured(Guid id, SetFlagRequest request, CancellationToken ct)
    {
        await admin.SetFeaturedAsync(id, request.Value, ct);
        return NoContent();
    }

    /// <summary>?search=email, event or reference&amp;status=Pending|Paid|Expired|Cancelled|Refunded&amp;page=1</summary>
    [HttpGet("orders")]
    public Task<PagedResult<AdminOrderResponse>> Orders(CancellationToken ct,
        [FromQuery] string? search = null, [FromQuery] string? status = null, [FromQuery] int page = 1) =>
        admin.SearchOrdersAsync(search, status, page, ct);

    [HttpGet("payouts")]
    public Task<IReadOnlyList<AdminPayoutResponse>> Payouts(CancellationToken ct) => admin.GetPayoutsAsync(ct);

    [HttpPost("payouts/{ticketId:guid}/retry")]
    public async Task<IActionResult> RetryPayout(Guid ticketId, CancellationToken ct) =>
        Ok(new MessageResponse(await admin.RetryPayoutAsync(ticketId, ct)
            ? "Payout sent."
            : "Not sent - it may already be paid, in progress, or the payment provider refused. It will be retried automatically."));

    [HttpGet("messages")]
    public Task<PagedResult<AdminMessageResponse>> Messages(CancellationToken ct,
        [FromQuery] string? search = null, [FromQuery] int page = 1) =>
        admin.GetMessagesAsync(search, page, ct);

    [HttpDelete("messages/{id:guid}")]
    public async Task<IActionResult> DeleteMessage(Guid id, CancellationToken ct)
    {
        await admin.DeleteMessageAsync(id, ct);
        return NoContent();
    }
}

/// <summary>
/// Search-engine content for the website's public pages, and the sitemap. The website's Netlify
/// edge function calls /api/seo/page and puts the result into the HTML it sends; Netlify serves
/// /sitemap.xml from here.
/// </summary>
[ApiController]
[AllowAnonymous]
public sealed class SeoController(SeoService seo, IConfiguration configuration) : ControllerBase
{
    /// <summary>?path=/events/{id}/{slug} | / | /lagos/concerts. 404 when the page has no public content.</summary>
    [HttpGet("api/seo/page")]
    public async Task<ActionResult<SeoPageResponse>> GetPage([FromQuery, StringLength(300)] string path, CancellationToken ct)
    {
        var page = await seo.GetPageAsync(path, WebBase, ApiBase, ct);
        if (page is null) return NotFound();
        Response.Headers.CacheControl = "public, max-age=300"; // 5 minutes: fresh enough for sold-out changes
        return page;
    }

    [HttpGet("sitemap.xml")]
    public async Task<IActionResult> Sitemap(CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=3600";
        return Content(await seo.GetSitemapAsync(WebBase, ct), "application/xml", System.Text.Encoding.UTF8);
    }

    private string WebBase => (configuration["WebApp:BaseUrl"] ?? "https://bash-event.netlify.app/").TrimEnd('/');

    /// <summary>This API's public address, for photo links. Behind the host's proxy the request looks like http, so https is assumed outside localhost.</summary>
    private string ApiBase => configuration["Api:PublicBaseUrl"]?.TrimEnd('/')
        ?? (Request.Host.Host is "localhost" or "127.0.0.1" ? $"{Request.Scheme}://{Request.Host}" : $"https://{Request.Host}");
}


/// <summary>
/// A helper's door scanner, opened from the link the host sent them. No account: the secret in
/// the link is the permission, and it only lets you check tickets in for that one event.
/// </summary>
[ApiController]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicies.Partner)]
[Route("api/scan/{token}")]
public sealed class DoorScanController(ScannerService scanner) : ControllerBase
{
    [HttpGet]
    public Task<ScannerSessionResponse> Open([StringLength(64)] string token, CancellationToken ct) => scanner.OpenAsync(token, ct);

    [HttpPost("check-in")]
    public Task<CheckInResponse> CheckIn([StringLength(64)] string token, CheckInRequest request, CancellationToken ct) =>
        scanner.CheckInAsync(token, request.Code, ct);
}


/// <summary>A ticket a friend sent: anyone with the link can see it; claiming it needs an account.</summary>
[ApiController]
[Route("api/shared-tickets/{token}")]
[EnableRateLimiting(RateLimitPolicies.Partner)]
public sealed class SharedTicketsController(TicketService tickets) : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public Task<SharedTicketResponse> Preview([StringLength(64)] string token, CancellationToken ct) => tickets.PreviewSharedAsync(token, ct);

    [HttpPost("claim")]
    [Authorize]
    public Task<TicketResponse> Claim([StringLength(64)] string token, CancellationToken ct) => tickets.ClaimSharedAsync(token, ct);
}
