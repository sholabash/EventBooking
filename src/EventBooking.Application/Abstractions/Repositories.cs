using EventBooking.Application.DTOs;
using EventBooking.Domain.Community;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Partners;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;
using EventBooking.Domain.Waitlist;

namespace EventBooking.Application.Abstractions;

public interface IUserRepository
{
    Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct);
    Task<User?> GetByIdAsync(Guid userId, CancellationToken ct);
    Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken ct);
    void Add(User user);
    /// <summary>Tracked (so changes are saved).</summary>
    Task<User?> GetTrackedByEmailAsync(string normalizedEmail, CancellationToken ct);
    Task<User?> GetByGoogleSubjectAsync(string googleSubject, CancellationToken ct);
    void AddResetToken(PasswordResetToken token);
    /// <summary>Tracked.</summary>
    Task<PasswordResetToken?> GetResetTokenAsync(string tokenHash, CancellationToken ct);
}

public interface IEventRepository
{
    /// <summary>Tracked, with its tiers.</summary>
    Task<Event?> GetByIdAsync(Guid eventId, CancellationToken ct);
    void Add(Event ev);
    void AddSeats(IEnumerable<Seat> seats);
    Task<HashSet<string>> GetSeatLabelsAsync(Guid eventId, CancellationToken ct);
    /// <summary>Deletes all of an event's seats (draft events only: nobody can hold them yet).</summary>
    Task DeleteSeatsAsync(Guid eventId, CancellationToken ct);
    Task<IReadOnlyList<Seat>> GetSeatsAsync(Guid eventId, CancellationToken ct);
    Task<IReadOnlyList<Seat>> GetSeatsByIdsAsync(Guid eventId, IReadOnlyCollection<Guid> seatIds, CancellationToken ct);
    Task<IReadOnlyList<Seat>> GetSeatsOfOrderAsync(Guid orderId, CancellationToken ct);
    /// <param name="category">Only this category (null = all).</param>
    /// <param name="startsBeforeUtc">Only events starting before this time (e.g. "this week"); null = any.</param>
    Task<PagedResult<EventSummaryResponse>> SearchPublishedAsync(string? search, string? city, EventCategory? category,
        DateTime nowUtc, DateTime? startsBeforeUtc, bool hotFirst, int page, int pageSize, CancellationToken ct,
        bool featuredOnly = false);
    Task<IReadOnlyList<EventSummaryResponse>> GetByOrganizerAsync(Guid organizerId, CancellationToken ct);
    Task<IReadOnlyList<EventSummaryResponse>> GetAllAsync(CancellationToken ct);
}

/// <summary>
/// ATOMIC inventory changes. Every method is one SQL UPDATE whose WHERE clause re-checks
/// availability, so the database - not C# - decides who gets the last ticket.
/// Call these only inside IUnitOfWork.InTransactionAsync.
/// </summary>
public interface IInventory
{
    /// <summary>Held += qty, only if Capacity - Sold - Held >= qty. False = not enough left.</summary>
    Task<bool> TryHoldTierAsync(Guid tierId, int quantity, CancellationToken ct);

    /// <summary>Held -= qty (checkout ended without payment).</summary>
    Task ReleaseTierHoldAsync(Guid tierId, int quantity, CancellationToken ct);

    /// <summary>Held -= qty, Sold += qty (payment confirmed).</summary>
    Task ConfirmTierHoldAsync(Guid tierId, int quantity, CancellationToken ct);

    /// <summary>Capacity = value, only if Sold + Held &lt;= value (you can't un-sell tickets). False = too low.</summary>
    Task<bool> TrySetTierCapacityAsync(Guid tierId, int capacity, CancellationToken ct);

    /// <summary>Price = value, only while nobody has bought or is paying for this tier. False = already selling.</summary>
    Task<bool> TrySetTierPriceAsync(Guid tierId, decimal price, CancellationToken ct);

    /// <summary>Sold -= qty (refund: tickets back on sale).</summary>
    Task ReturnSoldTierAsync(Guid tierId, int quantity, CancellationToken ct);

    /// <summary>Sold -= qty, Held += qty in one step (refunded tickets go straight to a waitlist offer).</summary>
    Task MoveSoldToHeldTierAsync(Guid tierId, int quantity, CancellationToken ct);

    /// <summary>Available -> Held for these seats, ALL or NOTHING. Returns how many were held.</summary>
    Task<int> HoldSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid orderId, CancellationToken ct);

    /// <summary>Held(by order) -> Available.</summary>
    Task<int> ReleaseSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid orderId, CancellationToken ct);

    /// <summary>Held(by order) -> Sold.</summary>
    Task<int> ConfirmSeatsAsync(Guid orderId, CancellationToken ct);

    /// <summary>Sold(by order) -> Available.</summary>
    Task<int> ReturnSoldSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid orderId, CancellationToken ct);

    /// <summary>Gives seats of one order to another, keeping them Held (for a waitlist offer).</summary>
    Task<int> TransferSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid fromOrderId, Guid toOrderId, CancellationToken ct);
}

public interface IOrderRepository
{
    void Add(Order order);
    /// <summary>Tracked, with lines.</summary>
    Task<Order?> GetByIdAsync(Guid orderId, CancellationToken ct);
    Task<Order?> GetByReferenceAsync(string reference, CancellationToken ct);
    Task<Order?> GetByIdempotencyKeyAsync(Guid userId, string key, CancellationToken ct);
    Task<IReadOnlyList<Guid>> GetDuePendingIdsAsync(DateTime nowUtc, int max, CancellationToken ct);
    Task<IReadOnlyList<Guid>> GetIdsForEventAsync(Guid eventId, OrderStatus status, CancellationToken ct);
    Task<IReadOnlyList<OrderSummaryResponse>> ListForUserAsync(Guid userId, CancellationToken ct);

    /// <summary>Every order of one squad (the leader's first), tracked.</summary>
    Task<IReadOnlyList<Order>> GetSquadAsync(string squadCode, CancellationToken ct);
}

public interface ITicketRepository
{
    void AddRange(IEnumerable<Ticket> tickets);
    Task<Ticket?> GetByIdAsync(Guid ticketId, CancellationToken ct);
    Task<Ticket?> GetByCodeAsync(Guid eventId, string code, CancellationToken ct);
    Task<IReadOnlyList<TicketResponse>> ListForUserAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<Ticket>> GetForOrderAsync(Guid orderId, CancellationToken ct);

    /// <summary>
    /// Valid -> CheckedIn in ONE statement. Returns false if the ticket wasn't Valid (already
    /// used, void, or wrong event) - two scanners at two doors can't both let the same ticket in.
    /// </summary>
    Task<bool> TryCheckInAsync(Guid eventId, string code, Guid staffUserId, DateTime nowUtc, CancellationToken ct);

    /// <summary>Valid (or Listed) -> Void for every ticket of an order. Returns how many changed.</summary>
    Task<int> VoidForOrderAsync(Guid orderId, CancellationToken ct);

    // ---- Fair resale ----

    /// <summary>Tracked, so a change is saved with a row-version check.</summary>
    Task<Ticket?> GetTrackedAsync(Guid ticketId, CancellationToken ct);
    /// <summary>The ticket behind a "send to a friend" link (tracked).</summary>
    Task<Ticket?> GetByShareTokenHashAsync(string tokenHash, CancellationToken ct);

    /// <summary>The oldest listing in this tier nobody is paying for right now (not the buyer's own). Tracked.</summary>
    Task<Ticket?> GetNextListingAsync(Guid eventId, Guid tierId, Guid excludeHolderUserId, CancellationToken ct);

    /// <summary>Open listings per tier, for the event page.</summary>
    Task<Dictionary<Guid, int>> CountListingsAsync(Guid eventId, CancellationToken ct);

    /// <summary>Resold tickets whose seller hasn't been paid yet (and no payout is running).</summary>
    Task<IReadOnlyList<Guid>> GetPayoutsDueAsync(int max, CancellationToken ct);
}

public interface IWaitlistRepository
{
    void Add(WaitlistEntry entry);
    Task<WaitlistEntry?> GetByIdAsync(Guid entryId, CancellationToken ct);
    Task<WaitlistEntry?> GetByOfferOrderIdAsync(Guid orderId, CancellationToken ct);
    Task<bool> HasActiveEntryAsync(Guid userId, Guid tierId, CancellationToken ct);
    /// <summary>The oldest Waiting entry for this tier asking for at most <paramref name="maxQuantity"/> tickets.</summary>
    Task<WaitlistEntry?> GetNextWaitingAsync(Guid tierId, int maxQuantity, CancellationToken ct);
    Task<IReadOnlyList<WaitlistEntry>> GetActiveForEventAsync(Guid eventId, CancellationToken ct);
    Task<IReadOnlyList<WaitlistEntryResponse>> ListForUserAsync(Guid userId, CancellationToken ct);
}

/// <summary>Read-only numbers for the organizer dashboard.</summary>
public interface IDashboardQueries
{
    Task<EventDashboardResponse> GetDashboardAsync(Event ev, CancellationToken ct);
    Task<PagedResult<AttendeeResponse>> GetAttendeesAsync(Guid eventId, string? search, int page, int pageSize, CancellationToken ct);

    /// <summary>Everyone holding a valid ticket, once each: for "the event has changed" emails.</summary>
    Task<IReadOnlyList<HolderContact>> GetTicketHolderContactsAsync(Guid eventId, CancellationToken ct);
}

public sealed record HolderContact(string Email, string FullName);

/// <summary>Follows, chat, photos, API keys and referrals.</summary>
public interface ICommunityRepository
{
    // Follow + chat (per event SERIES)
    Task<EventFollow?> GetFollowAsync(Guid seriesId, Guid userId, CancellationToken ct);
    void AddFollow(EventFollow follow);
    void RemoveFollow(EventFollow follow);
    Task<int> CountFollowersAsync(Guid seriesId, CancellationToken ct);
    Task<bool> HasTicketInSeriesAsync(Guid seriesId, Guid userId, CancellationToken ct);
    /// <summary>Followers + ticket holders, counted once each.</summary>
    Task<int> CountMembersAsync(Guid seriesId, CancellationToken ct);
    void AddMessage(ChatMessage message);
    Task<ChatMessage?> GetMessageAsync(Guid messageId, CancellationToken ct);
    Task<DateTime?> GetLastMessageTimeAsync(Guid seriesId, Guid userId, CancellationToken ct);
    /// <summary>Newest <paramref name="max"/> messages (after <paramref name="afterUtc"/> if given), oldest first.</summary>
    Task<IReadOnlyList<ChatMessageResponse>> GetMessagesAsync(Guid seriesId, Guid organizerId, Guid? viewerId,
        DateTime? afterUtc, int max, CancellationToken ct);

    // Photos
    Task<IReadOnlyList<Guid>> GetPhotoIdsAsync(Guid eventId, CancellationToken ct);
    Task<EventPhoto?> GetPhotoAsync(Guid eventId, Guid photoId, CancellationToken ct);
    void AddPhoto(EventPhoto photo);
    void RemovePhoto(EventPhoto photo);

    // Partner API keys
    void AddApiKey(ApiKey key);
    Task<ApiKey?> GetApiKeyAsync(Guid keyId, CancellationToken ct);
    Task<ApiKey?> GetApiKeyByHashAsync(string keyHash, CancellationToken ct);
    Task<IReadOnlyList<ApiKey>> GetApiKeysAsync(Guid organizerId, CancellationToken ct);

    // Referrals
    Task<User?> GetUserByReferralCodeAsync(string code, CancellationToken ct);
    /// <summary>Hosts who signed up with this user's link, with the ticket revenue of their paid orders.</summary>
    Task<IReadOnlyList<(string FullName, DateTime JoinedAtUtc, int Events, decimal Revenue)>> GetReferredHostsAsync(Guid referrerId, CancellationToken ct);
}

/// <summary>Read-only numbers and lists for the admin backend (every user, event and order).</summary>
public interface IAdminQueries
{
    Task<AdminOverviewResponse> GetOverviewAsync(DateTime nowUtc, BookingSettings settings, CancellationToken ct);
    Task<PagedResult<AdminUserResponse>> SearchUsersAsync(string? search, string? filter, int page, int pageSize, CancellationToken ct);
    Task<AdminUserResponse?> GetUserAsync(Guid userId, CancellationToken ct);
    Task<PagedResult<AdminEventResponse>> SearchEventsAsync(string? search, string? status, int page, int pageSize, CancellationToken ct);
    Task<PagedResult<AdminOrderResponse>> SearchOrdersAsync(string? search, string? status, int page, int pageSize, CancellationToken ct);
    Task<IReadOnlyList<AdminPayoutResponse>> GetPayoutsAsync(DateTime nowUtc, CancellationToken ct);
    Task<PagedResult<AdminMessageResponse>> GetMessagesAsync(string? search, int page, int pageSize, CancellationToken ct);
    Task<PagedResult<AdminActivityResponse>> GetActivityAsync(string? area, string? search, bool importantOnly, int page, int pageSize, CancellationToken ct);
    /// <summary>New lines since the admin last looked (not counting their own), capped at 99.</summary>
    Task<int> CountUnseenActivityAsync(Guid adminId, DateTime? seenAtUtc, CancellationToken ct);
}


/// <summary>The admins' activity feed. Most lines are written automatically on save; this is for the rest.</summary>
public interface IActivityLog
{
    /// <summary>Adds a line; it's saved with the next CommitAsync.</summary>
    void Add(EventBooking.Domain.Admin.ActivityEntry entry);
}

/// <summary>Door-team scanner links.</summary>
public interface IScannerLinkRepository
{
    void Add(ScannerLink link);
    Task<ScannerLink?> GetAsync(Guid eventId, Guid linkId, CancellationToken ct);
    Task<ScannerLink?> GetByTokenHashAsync(string tokenHash, CancellationToken ct);
    Task<IReadOnlyList<ScannerLink>> ListForEventAsync(Guid eventId, CancellationToken ct);
    Task<int> CountActiveAsync(Guid eventId, CancellationToken ct);
    /// <summary>ScanCount += 1 in one statement (two helpers scanning at once never lose a count).</summary>
    Task RecordScanAsync(Guid linkId, DateTime nowUtc, CancellationToken ct);
}

/// <summary>Digital wallet passes (Google Wallet). Disabled until the issuer account is configured.</summary>
public interface IWalletPassIssuer
{
    bool IsEnabled { get; }

    /// <summary>A "Save to Google Wallet" link for one ticket. The pass shows the ticket's QR code.</summary>
    string CreateSaveUrl(WalletTicket ticket);
}

public sealed record WalletTicket(
    Guid TicketId, Guid EventId, string EventTitle, string Venue, string City,
    DateTime StartsAtUtc, DateTime EndsAtUtc, string TierName, string? SeatLabel, string Code, string HolderName);
