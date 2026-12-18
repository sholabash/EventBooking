using EventBooking.Application.DTOs;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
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
}

public interface IEventRepository
{
    /// <summary>Tracked, with its tiers.</summary>
    Task<Event?> GetByIdAsync(Guid eventId, CancellationToken ct);
    void Add(Event ev);
    void AddSeats(IEnumerable<Seat> seats);
    Task<HashSet<string>> GetSeatLabelsAsync(Guid eventId, CancellationToken ct);
    Task<IReadOnlyList<Seat>> GetSeatsAsync(Guid eventId, CancellationToken ct);
    Task<IReadOnlyList<Seat>> GetSeatsByIdsAsync(Guid eventId, IReadOnlyCollection<Guid> seatIds, CancellationToken ct);
    Task<IReadOnlyList<Seat>> GetSeatsOfOrderAsync(Guid orderId, CancellationToken ct);
    Task<PagedResult<EventSummaryResponse>> SearchPublishedAsync(string? search, string? city, DateTime nowUtc, int page, int pageSize, CancellationToken ct);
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

    /// <summary>Valid -> Void for every ticket of an order. Returns how many changed.</summary>
    Task<int> VoidForOrderAsync(Guid orderId, CancellationToken ct);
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
}
