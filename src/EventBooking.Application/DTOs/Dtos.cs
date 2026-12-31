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
    /// <summary>Optional: the referral code from a host's invite link.</summary>
    [StringLength(20)] public string? ReferralCode { get; init; }
}

public sealed class LoginRequest
{
    [Required] public string Email { get; init; } = "";
    [Required] public string Password { get; init; } = "";
}

/// <summary>The ID token Google's sign-in button gives the browser.</summary>
public sealed class GoogleLoginRequest
{
    [Required, StringLength(4096)] public string IdToken { get; init; } = "";
}

public sealed class ForgotPasswordRequest
{
    [Required, EmailAddress, StringLength(256)] public string Email { get; init; } = "";
}

public sealed class ResetPasswordRequest
{
    [Required, StringLength(100)] public string Token { get; init; } = "";
    [Required, StringLength(128, MinimumLength = 8)] public string Password { get; init; } = "";
}

/// <summary>What the login page needs to know. GoogleClientId is null when Google sign-in isn't set up.</summary>
public sealed record AuthConfigResponse(string? GoogleClientId, bool GoogleWallet = false);

public sealed record WalletLinkResponse(string Url);

public sealed record MessageResponse(string Message);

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
    /// <summary>Music, Party, Tech, Business, Comedy, Arts, Sports, FoodAndDrink, Wellness, Community or Other.</summary>
    [StringLength(20)] public string Category { get; init; } = "Other";
    /// <summary>One highlight per line: line-up, dress code, parking...</summary>
    [StringLength(2000)] public string WhatToExpect { get; init; } = "";
    /// <summary>"Named tickets only". Null keeps the current setting.</summary>
    public bool? RequireNamedTickets { get; init; }
    /// <summary>Ticket, Pass or Invite. Null keeps the current setting.</summary>
    [StringLength(10)] public string? AdmissionType { get; init; }
    /// <summary>Invite-only (hidden from listings and Google). Null keeps the current setting.</summary>
    public bool? IsPrivate { get; init; }
}

/// <summary>Change a tier. Leave a field null to keep it.</summary>
public sealed class UpdateTierRequest
{
    [StringLength(40, MinimumLength = 1)] public string? Name { get; init; }
    [Range(0, 10_000_000)] public decimal? Price { get; init; }
    [Range(1, 100_000)] public int? Capacity { get; init; }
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

/// <summary>Price is ALL-IN: what the buyer pays, fees included. ResaleAvailable = fans' tickets on offer at face value.</summary>
public sealed record TierResponse(Guid Id, string Name, decimal Price, int Capacity, int Available, bool SoldOut,
    int ResaleAvailable = 0);

public sealed record EventSummaryResponse(
    Guid Id, string Title, string Venue, string City, DateTime StartsAtUtc, string SeatingMode, string Status,
    string Currency, decimal? FromPrice, bool SoldOut,
    string Category = "Other", int TicketsLeft = 0, int Capacity = 0, Guid? CoverPhotoId = null, int Sold = 0,
    bool IsFeatured = false, bool IsPrivate = false, string AdmissionType = "Ticket");

public sealed record EventResponse(
    Guid Id, Guid OrganizerId, string Title, string Description, string Venue, string City,
    DateTime StartsAtUtc, DateTime EndsAtUtc, string SeatingMode, string Status, string Currency,
    bool OnSale, IReadOnlyList<TierResponse> Tiers, string Category = "Other",
    string WhatToExpect = "", Guid SeriesId = default, Guid? PreviousEditionId = null,
    IReadOnlyList<Guid>? PhotoIds = null, int Followers = 0, bool RequireNamedTickets = false,
    string AdmissionType = "Ticket", bool IsPrivate = false);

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
    bool IsWaitlistOffer, bool CanRefund, IReadOnlyList<OrderLineResponse> Lines,
    string? SquadCode = null, bool IsSquadLeader = false, bool IsResale = false);

public sealed record OrderSummaryResponse(
    Guid Id, Guid EventId, string EventTitle, DateTime EventStartsAtUtc, string Status, decimal Total, string Currency,
    int Tickets, DateTime CreatedAtUtc, DateTime ExpiresAtUtc);

// ---------------- Squad tickets ----------------

/// <summary>One person's share in a squad, as everyone in the squad sees it (first name only).</summary>
public sealed record SquadMemberResponse(string FirstName, string Status, int Tickets, bool IsLeader, bool IsYou);

/// <summary>
/// The squad page. OpenShares = tickets still held in the leader's order that a friend can claim.
/// MyOrderId = the caller's own order in this squad, if they have one.
/// </summary>
public sealed record SquadResponse(
    string Code, Guid EventId, string EventTitle, string Venue, DateTime StartsAtUtc, string Currency,
    decimal SharePrice, string LeaderFirstName, DateTime ExpiresAtUtc, bool Open,
    int TotalTickets, int PaidTickets, int ClaimedTickets, int OpenShares,
    IReadOnlyList<SquadMemberResponse> Members, Guid? MyOrderId);

/// <summary>
/// One line in a squad's group chat: a message, or an automatic update
/// (Kind = "message", "started", "joined" or "paid").
/// </summary>
public sealed record SquadChatItem(string Id, string Kind, string FirstName, bool IsLeader, bool IsMine, string? Body, DateTime AtUtc);

public sealed record SquadChatResponse(string Code, bool CanChat, IReadOnlyList<SquadChatItem> Items);

public sealed record PaymentStartResponse(string AuthorizationUrl, bool CompletedWithoutPayment);

/// <summary>Result of checking a payment: Paid, or why not.</summary>
public sealed record PaymentResultResponse(Guid OrderId, string OrderStatus, bool Paid, string Message);

// ---------------- Tickets + check-in ----------------

public sealed record TicketResponse(
    Guid Id, Guid OrderId, Guid EventId, string EventTitle, string Venue, DateTime StartsAtUtc,
    string TierName, string? SeatLabel, string Code, string Status, DateTime? CheckedInAtUtc,
    bool Resold = false, bool ResalePending = false,
    bool ShareOpen = false, string? ReceivedFrom = null, bool CanResell = true,
    string? GuestName = null, bool NameRequired = false, bool NameLocked = false, string AdmissionType = "Ticket");

public sealed class SetGuestNameRequest
{
    /// <summary>Empty clears the name.</summary>
    [StringLength(60)] public string? Name { get; init; }
}

/// <summary>The secret part of a "send to a friend" link (/t/{token}). Returned once.</summary>
public sealed record TicketShareResponse(string Token);

/// <summary>What the friend sees when they open a shared ticket link.</summary>
public sealed record SharedTicketResponse(bool Works, string Message, string? FromFirstName, Guid? EventId,
    string? EventTitle, string? Venue, string? City, DateTime? StartsAtUtc, string? TierName, string? SeatLabel, bool IsYours = false);

public sealed record ResaleActionResponse(Guid TicketId, string Status, string Message);

// ---------------- Door team (scanner links) ----------------

// ---------------- Admin activity feed ----------------

public sealed record AdminActivityResponse(Guid Id, DateTime AtUtc, string Area, string Action, string Summary, bool Important,
    Guid? ActorUserId, string? ActorName, string? ActorEmail, Guid? EventId, string? EventTitle);

public sealed record UnseenCountResponse(int Count);

public sealed record ScannerLinkResponse(Guid Id, string Name, bool Active, int ScanCount, DateTime? LastScanAtUtc, DateTime CreatedAtUtc);

/// <summary>Token is the secret part of the link (/scan/{token}); it's only ever returned here, once.</summary>
public sealed record ScannerLinkCreatedResponse(ScannerLinkResponse Link, string Token);

public sealed class CreateScannerLinkRequest
{
    [Required, StringLength(40, MinimumLength = 1)] public string Name { get; init; } = "";
}

/// <summary>What a helper's phone shows when they open their link.</summary>
public sealed record ScannerSessionResponse(bool Works, string Message, string? LinkName, Guid? EventId, string? EventTitle,
    string? Venue, DateTime? StartsAtUtc);

/// <param name="CheckId">Named-tickets event: the door should check that the guest's ID matches HolderName.</param>
public sealed record CheckInResponse(bool Admitted, string Message, string? TierName, string? SeatLabel, string? HolderName,
    bool CheckId = false);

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

/// <summary>Revenue = what buyers paid (all-in). NetPayout = Revenue - ServiceFee: what the organizer receives.</summary>
public sealed record EventDashboardResponse(
    Guid EventId, string Title, string Status, string Currency, DateTime StartsAtUtc,
    int TicketsSold, int Capacity, decimal Revenue, decimal Refunded, int CheckedIn, int PaidOrders, int WaitingPeople,
    IReadOnlyList<TierSalesResponse> Tiers,
    decimal ServiceFeePercent = 0, decimal ServiceFee = 0, decimal NetPayout = 0, int ResoldTickets = 0, int SquadOrders = 0,
    int PaidTickets = 0, decimal ServiceFeePerTicket = 0);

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

// ---------------- Community: follow + chat ----------------

public sealed class PostMessageRequest
{
    [Required, StringLength(1000, MinimumLength = 1)] public string Body { get; init; } = "";
}

public sealed record ChatMessageResponse(Guid Id, string AuthorFirstName, bool IsOrganizer, bool IsMine, string? Body,
    bool Deleted, DateTime SentAtUtc);

/// <summary>
/// The community of an event series. Members = followers + ticket holders + the organizer.
/// Only members see the messages; anyone can follow (no ticket needed) to become a member.
/// </summary>
public sealed record CommunityResponse(Guid EventId, Guid SeriesId, int Followers, int Members,
    bool IsFollowing, bool IsMember, bool CanModerate, IReadOnlyList<ChatMessageResponse> Messages);

// ---------------- Host tools ----------------

public sealed class NextEditionRequest
{
    public DateTime StartsAtUtc { get; init; }
    public DateTime EndsAtUtc { get; init; }
}

public sealed class ComplimentaryRequest
{
    [Required, EmailAddress, StringLength(256)] public string Email { get; init; } = "";
    [Required] public Guid TierId { get; init; }
    [Range(1, 10)] public int Quantity { get; init; } = 1;
}

public sealed record ComplimentaryResponse(Guid OrderId, string RecipientName, string TierName, int Quantity, string Message);

public sealed record ReferredHostResponse(string FullName, DateTime JoinedAtUtc, int Events, decimal TicketRevenue, decimal YourReward);

/// <summary>Referral programme: RewardPercent of each referred host's ticket revenue, up to RewardCap in total.</summary>
public sealed record ReferralSummaryResponse(string Code, decimal RewardPercent, decimal RewardCap, string Currency,
    decimal Earned, IReadOnlyList<ReferredHostResponse> Hosts);

// ---------------- Partner API ----------------

public sealed class CreateApiKeyRequest
{
    [Required, StringLength(60, MinimumLength = 1)] public string Name { get; init; } = "";
}

public sealed record ApiKeyResponse(Guid Id, string Name, string Prefix, DateTime CreatedAtUtc, DateTime? LastUsedAtUtc, bool Active);

/// <summary>Secret is shown ONCE - store it somewhere safe.</summary>
public sealed record CreatedApiKeyResponse(ApiKeyResponse Key, string Secret);

/// <summary>An event for partner websites. CheckoutPath = the page on our site where buyers pay.</summary>
public sealed record PartnerEventResponse(EventResponse Event, string CheckoutPath);

// ---------------- Admin ----------------

public sealed record DailyCount(DateTime DayUtc, int Count);

public sealed record AdminOverviewResponse(
    int Users, int NewUsers7Days, int Admins, int SuspendedUsers,
    int Events, int PublishedUpcoming, int TicketsSold, int PaidOrders,
    decimal Revenue, decimal Refunded, decimal ServiceFeePercent, decimal ServiceFees,
    int ResalePayoutsWaiting, int ResalePayoutsStuck, int ChatMessages7Days,
    IReadOnlyList<DailyCount> SignupsLast14Days, IReadOnlyList<DailyCount> TicketsLast14Days);

public sealed record AdminUserResponse(Guid Id, string FullName, string Email, string Role, DateTime CreatedAtUtc,
    bool Suspended, bool HasGoogle, bool HasPassword, int Events, int PaidOrders);

public sealed record AdminUserDetailResponse(AdminUserResponse User, IReadOnlyList<OrderSummaryResponse> Orders,
    IReadOnlyList<EventSummaryResponse> Events);

public sealed record AdminEventResponse(EventSummaryResponse Event, string OrganizerName, string OrganizerEmail, decimal Revenue);

public sealed record AdminOrderResponse(Guid Id, Guid EventId, string EventTitle, string BuyerName, string BuyerEmail,
    string Status, decimal Total, string Currency, DateTime CreatedAtUtc, string? PaymentReference,
    bool IsResale, bool IsSquad, bool IsComplimentary);

public sealed record AdminPayoutResponse(Guid TicketId, string EventTitle, string SellerEmail, string TierName,
    DateTime ResoldAtUtc, string Status);

public sealed record AdminMessageResponse(Guid Id, Guid EventId, string EventTitle, string AuthorName, string AuthorEmail,
    string? Body, bool Deleted, DateTime SentAtUtc);

public sealed class SetFlagRequest
{
    public bool Value { get; init; }
}

// ---------------- SEO ----------------

/// <summary>
/// What a page needs for search engines and link previews. The website's edge function puts it into
/// the page's HTML before sending it: title + meta tags in the head, BodyHtml where the app will load.
/// </summary>
public sealed record SeoPageResponse(string Title, string Description, string CanonicalUrl, string? ImageUrl,
    string? JsonLd, string BodyHtml, bool NoIndex = false);

