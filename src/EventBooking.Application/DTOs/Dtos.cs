using System.ComponentModel.DataAnnotations;

namespace EventBooking.Application.DTOs;

// Request bodies are classes with validation attributes ([ApiController] returns 400 automatically).
// Responses are records. The Blazor app uses these same types, so both sides always agree.

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

// ---------------- Auth ----------------

public sealed record AuthToken(string AccessToken, DateTime ExpiresAtUtc);

public sealed record AuthResponse(Guid UserId, string Email, string FullName, string Role, string AccessToken, DateTime ExpiresAtUtc);

public sealed class RegisterRequest
{
    [Required, EmailAddress, StringLength(256)] public string Email { get; init; } = "";
    [Required, StringLength(100)] public string FullName { get; init; } = "";
    [Required, StringLength(128, MinimumLength = 8)] public string Password { get; init; } = "";
    /// <summary>"Attendee" or "Organizer".</summary>
    [Required] public string Role { get; init; } = "Attendee";
}

public sealed class LoginRequest
{
    [Required] public string Email { get; init; } = "";
    [Required] public string Password { get; init; } = "";
}

// ---------------- Events (organizer) ----------------

public sealed class EventDetailsRequest
{
    [Required, StringLength(120, MinimumLength = 3)] public string Title { get; init; } = "";
    [StringLength(4000)] public string Description { get; init; } = "";
    [Required, StringLength(150)] public string Venue { get; init; } = "";
    [Required, StringLength(80)] public string City { get; init; } = "";
    public DateTime StartsAtUtc { get; init; }
    public DateTime EndsAtUtc { get; init; }
    /// <summary>"Tiered" or "Reserved". Ignored on update.</summary>
    public string SeatingMode { get; init; } = "Tiered";
}

public sealed class AddTierRequest
{
    [Required, StringLength(40)] public string Name { get; init; } = "";
    [Range(0, 10_000_000)] public decimal Price { get; init; }
    /// <summary>Tiered events only. Reserved events get capacity from their seats.</summary>
    [Range(0, 100_000)] public int Capacity { get; init; }
}

public sealed class AddSeatSectionRequest
{
    [Required] public Guid TierId { get; init; }
    [Required, StringLength(1, MinimumLength = 1)] public string FromRow { get; init; } = "A";
    [Required, StringLength(1, MinimumLength = 1)] public string ToRow { get; init; } = "A";
    [Range(1, 60)] public int SeatsPerRow { get; init; }
}

public sealed class CheckInRequest
{
    [Required, StringLength(40)] public string Code { get; init; } = "";
}

// ---------------- Events (public) ----------------

public sealed record TierResponse(Guid Id, string Name, decimal Price, int Capacity, int Available, bool SoldOut);

public sealed record EventSummaryResponse(
    Guid Id, string Title, string Venue, string City, DateTime StartsAtUtc, string SeatingMode, string Status,
    string Currency, decimal? FromPrice, bool SoldOut);

public sealed record EventResponse(
    Guid Id, Guid OrganizerId, string Title, string Description, string Venue, string City,
    DateTime StartsAtUtc, DateTime EndsAtUtc, string SeatingMode, string Status, string Currency,
    bool OnSale, IReadOnlyList<TierResponse> Tiers);

public sealed record SeatResponse(Guid Id, Guid TierId, string Row, int Number, string Label, string Status);

public sealed record SeatMapResponse(Guid EventId, IReadOnlyList<TierResponse> Tiers, IReadOnlyList<SeatResponse> Seats);

// ---------------- Orders + payment ----------------

public sealed class TierQuantityRequest
{
    [Required] public Guid TierId { get; init; }
    [Range(1, 10)] public int Quantity { get; init; }
}

/// <summary>Send Items for a Tiered event, or SeatIds for a Reserved event.</summary>
public sealed class CreateOrderRequest
{
    [Required] public Guid EventId { get; init; }
    public List<TierQuantityRequest> Items { get; init; } = [];
    public List<Guid> SeatIds { get; init; } = [];
}

public sealed class StartPaymentRequest
{
    /// <summary>The web page the payment provider sends the buyer back to.</summary>
    [Required, Url] public string CallbackUrl { get; init; } = "";
}

public sealed class VerifyPaymentRequest
{
    [Required, StringLength(100)] public string Reference { get; init; } = "";
}

public sealed record OrderLineResponse(Guid TierId, string TierName, string? SeatLabel, decimal UnitPrice, int Quantity);

public sealed record OrderResponse(
    Guid Id, Guid EventId, string EventTitle, string Status, decimal Total, string Currency,
    DateTime CreatedAtUtc, DateTime ExpiresAtUtc, DateTime? PaidAtUtc, string? PaymentReference,
    bool IsWaitlistOffer, bool CanRefund, IReadOnlyList<OrderLineResponse> Lines);

public sealed record OrderSummaryResponse(
    Guid Id, Guid EventId, string EventTitle, DateTime EventStartsAtUtc, string Status, decimal Total, string Currency,
    int Tickets, DateTime CreatedAtUtc, DateTime ExpiresAtUtc);

public sealed record PaymentStartResponse(string AuthorizationUrl, bool CompletedWithoutPayment);

/// <summary>Result of checking a payment: Paid, or why not.</summary>
public sealed record PaymentResultResponse(Guid OrderId, string OrderStatus, bool Paid, string Message);

// ---------------- Tickets + check-in ----------------

public sealed record TicketResponse(
    Guid Id, Guid OrderId, Guid EventId, string EventTitle, string Venue, DateTime StartsAtUtc,
    string TierName, string? SeatLabel, string Code, string Status, DateTime? CheckedInAtUtc);

public sealed record CheckInResponse(bool Admitted, string Message, string? TierName, string? SeatLabel, string? HolderName);

// ---------------- Waitlist ----------------

public sealed class JoinWaitlistRequest
{
    [Required] public Guid TierId { get; init; }
    [Range(1, 4)] public int Quantity { get; init; } = 1;
}

public sealed record WaitlistEntryResponse(
    Guid Id, Guid EventId, string EventTitle, Guid TierId, string TierName, int Quantity, string Status,
    int? Position, DateTime JoinedAtUtc, DateTime? OfferExpiresAtUtc, Guid? OfferOrderId);

// ---------------- Organizer dashboard ----------------

public sealed record TierSalesResponse(Guid TierId, string Name, decimal Price, int Capacity, int Sold, int Held,
    int Available, decimal Revenue, int Waiting);

public sealed record EventDashboardResponse(
    Guid EventId, string Title, string Status, string Currency, DateTime StartsAtUtc,
    int TicketsSold, int Capacity, decimal Revenue, decimal Refunded, int CheckedIn, int PaidOrders, int WaitingPeople,
    IReadOnlyList<TierSalesResponse> Tiers);

public sealed record AttendeeResponse(string FullName, string Email, string TierName, string? SeatLabel,
    string CodeEnd, string Status, DateTime? CheckedInAtUtc);

// ---------------- Discover (real events from outside, via SerpApi / Google Events) ----------------

/// <summary>An event happening in the city that is sold ELSEWHERE - we only link to it.</summary>
public sealed record ExternalEventResponse(
    string Title, string? When, string? StartDate, string? Venue, string? Address,
    string? Link, string? TicketSource, string? Thumbnail);

/// <summary>Enabled = false when no SerpApi key is configured (the website then hides the section).</summary>
public sealed record DiscoverResponse(bool Enabled, string City, IReadOnlyList<ExternalEventResponse> Events, DateTime? FetchedAtUtc,
    string? Query = null);
