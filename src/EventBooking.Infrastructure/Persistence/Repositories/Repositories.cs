using EventBooking.Application.Abstractions;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;
using EventBooking.Domain.Waitlist;
using Microsoft.EntityFrameworkCore;

namespace EventBooking.Infrastructure.Persistence.Repositories;

internal sealed class UserRepository(AppDbContext db) : IUserRepository
{
    public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == normalizedEmail, ct);

    public Task<User?> GetByIdAsync(Guid userId, CancellationToken ct) =>
        db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);

    public Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Email == normalizedEmail, ct);

    public void Add(User user) => db.Users.Add(user);

    public Task<User?> GetTrackedByEmailAsync(string normalizedEmail, CancellationToken ct) =>
        db.Users.SingleOrDefaultAsync(u => u.Email == normalizedEmail, ct);

    public Task<User?> GetByGoogleSubjectAsync(string googleSubject, CancellationToken ct) =>
        db.Users.SingleOrDefaultAsync(u => u.GoogleSubject == googleSubject, ct);

    public void AddResetToken(PasswordResetToken token) => db.PasswordResetTokens.Add(token);

    public Task<PasswordResetToken?> GetResetTokenAsync(string tokenHash, CancellationToken ct) =>
        db.PasswordResetTokens.SingleOrDefaultAsync(t => t.TokenHash == tokenHash, ct);
}

internal sealed class EventRepository(AppDbContext db) : IEventRepository
{
    // Tiers come along automatically (AutoInclude in EventConfiguration).
    public Task<Event?> GetByIdAsync(Guid eventId, CancellationToken ct) =>
        db.Events.SingleOrDefaultAsync(e => e.Id == eventId, ct);

    public void Add(Event ev) => db.Events.Add(ev);

    public void AddSeats(IEnumerable<Seat> seats) => db.Seats.AddRange(seats);

    public Task DeleteSeatsAsync(Guid eventId, CancellationToken ct) =>
        db.Seats.Where(s => s.EventId == eventId).ExecuteDeleteAsync(ct);

    public async Task<HashSet<string>> GetSeatLabelsAsync(Guid eventId, CancellationToken ct) =>
        (await db.Seats.Where(s => s.EventId == eventId).Select(s => s.Label).ToListAsync(ct)).ToHashSet();

    public async Task<IReadOnlyList<Seat>> GetSeatsAsync(Guid eventId, CancellationToken ct) =>
        await db.Seats.AsNoTracking().Where(s => s.EventId == eventId)
            .OrderBy(s => s.Row).ThenBy(s => s.Number).ToListAsync(ct);

    public async Task<IReadOnlyList<Seat>> GetSeatsByIdsAsync(Guid eventId, IReadOnlyCollection<Guid> seatIds, CancellationToken ct) =>
        await db.Seats.AsNoTracking().Where(s => s.EventId == eventId && seatIds.Contains(s.Id)).ToListAsync(ct);

    public async Task<IReadOnlyList<Seat>> GetSeatsOfOrderAsync(Guid orderId, CancellationToken ct) =>
        await db.Seats.AsNoTracking().Where(s => s.OrderId == orderId).ToListAsync(ct);

    public async Task<PagedResult<EventSummaryResponse>> SearchPublishedAsync(
        string? search, string? city, EventCategory? category, DateTime nowUtc, DateTime? startsBeforeUtc,
        bool hotFirst, int page, int pageSize, CancellationToken ct, bool featuredOnly = false)
    {
        var query = db.Events.AsNoTracking()
            .Where(e => e.Status == EventStatus.Published && e.StartsAtUtc > nowUtc && !e.IsPrivate); // private = invite-only

        if (featuredOnly)
            query = query.Where(e => e.IsFeatured);
        if (category is { } cat)
            query = query.Where(e => e.Category == cat);
        if (startsBeforeUtc is { } before)
            query = query.Where(e => e.StartsAtUtc < before);

        if (search is not null)
        {
            var pattern = Like.Contains(search);
            query = query.Where(e => EF.Functions.ILike(e.Title, pattern, Like.Escape) || EF.Functions.ILike(e.Venue, pattern, Like.Escape));
        }
        if (city is not null)
            query = query.Where(e => EF.Functions.ILike(e.City, Like.Exact(city), Like.Escape));

        // "Hot right now": events that have sold at least one ticket, the biggest share of capacity first.
        if (hotFirst)
            query = query.Where(e => e.Tiers.Any(t => t.Sold > 0));

        var total = await query.CountAsync(ct);
        var ordered = hotFirst
            ? query.OrderByDescending(e => (double)(e.Tiers.Sum(t => (int?)t.Sold) ?? 0) / ((e.Tiers.Sum(t => (int?)t.Capacity) ?? 0) + 1))
                   .ThenBy(e => e.StartsAtUtc)
            : query.OrderBy(e => e.StartsAtUtc);
        var rows = await Summaries(ordered.Skip((page - 1) * pageSize).Take(pageSize), ct);
        return new PagedResult<EventSummaryResponse>(rows, page, pageSize, total);
    }

    public async Task<IReadOnlyList<EventSummaryResponse>> GetByOrganizerAsync(Guid organizerId, CancellationToken ct) =>
        await Summaries(db.Events.AsNoTracking().Where(e => e.OrganizerId == organizerId).OrderByDescending(e => e.StartsAtUtc), ct);

    /// <summary>Every event from every organizer (admins only).</summary>
    public async Task<IReadOnlyList<EventSummaryResponse>> GetAllAsync(CancellationToken ct) =>
        await Summaries(db.Events.AsNoTracking().OrderByDescending(e => e.StartsAtUtc), ct);

    /// <summary>One SQL query: event columns + "cheapest tier", "any tickets left?" and the cover photo as sub-queries.</summary>
    private async Task<List<EventSummaryResponse>> Summaries(IQueryable<Event> query, CancellationToken ct)
    {
        var rows = await query.Select(e => new
            {
                e.Id, e.Title, e.Venue, e.City, e.StartsAtUtc, e.SeatingMode, e.Status, e.Currency, e.Category,
                FromPrice = e.Tiers.Min(t => (decimal?)t.Price),
                SoldOut = e.Tiers.Any() && e.Tiers.All(t => t.Capacity - t.Sold - t.Held <= 0),
                Left = e.Tiers.Sum(t => (int?)(t.Capacity - t.Sold - t.Held)) ?? 0, // SUM of no rows is NULL
                Capacity = e.Tiers.Sum(t => (int?)t.Capacity) ?? 0,
                Sold = e.Tiers.Sum(t => (int?)t.Sold) ?? 0,
                e.IsFeatured, e.IsPrivate, e.AdmissionType,
                Cover = db.EventPhotos.Where(p => p.EventId == e.Id).OrderBy(p => p.SortOrder).Select(p => (Guid?)p.Id).FirstOrDefault()
            })
            .ToListAsync(ct);

        return rows.Select(r => new EventSummaryResponse(r.Id, r.Title, r.Venue, r.City, r.StartsAtUtc,
            r.SeatingMode.ToString(), r.Status.ToString(), r.Currency, r.FromPrice, r.SoldOut,
            r.Category.ToString(), Math.Max(0, r.Left), r.Capacity, r.Cover, r.Sold, r.IsFeatured, r.IsPrivate, r.AdmissionType.ToString())).ToList();
    }
}

internal sealed class OrderRepository(AppDbContext db) : IOrderRepository
{
    public void Add(Order order) => db.Orders.Add(order);

    public Task<Order?> GetByIdAsync(Guid orderId, CancellationToken ct) =>
        db.Orders.SingleOrDefaultAsync(o => o.Id == orderId, ct);

    public Task<Order?> GetByReferenceAsync(string reference, CancellationToken ct) =>
        db.Orders.SingleOrDefaultAsync(o => o.PaymentReference == reference, ct);

    public Task<Order?> GetByIdempotencyKeyAsync(Guid userId, string key, CancellationToken ct) =>
        db.Orders.SingleOrDefaultAsync(o => o.UserId == userId && o.IdempotencyKey == key, ct);

    public async Task<IReadOnlyList<Guid>> GetDuePendingIdsAsync(DateTime nowUtc, int max, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Where(o => o.Status == OrderStatus.Pending && o.ExpiresAtUtc <= nowUtc)
            .OrderBy(o => o.ExpiresAtUtc).Select(o => o.Id).Take(max).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetIdsForEventAsync(Guid eventId, OrderStatus status, CancellationToken ct) =>
        await db.Orders.AsNoTracking().Where(o => o.EventId == eventId && o.Status == status)
            .Select(o => o.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<OrderSummaryResponse>> ListForUserAsync(Guid userId, CancellationToken ct)
    {
        var rows = await (
                from o in db.Orders.AsNoTracking()
                join e in db.Events.AsNoTracking() on o.EventId equals e.Id
                where o.UserId == userId
                orderby o.CreatedAtUtc descending
                select new { o.Id, o.EventId, e.Title, e.StartsAtUtc, o.Status, o.Total, o.Currency,
                    Tickets = o.Lines.Sum(l => l.Quantity), o.CreatedAtUtc, o.ExpiresAtUtc })
            .Take(100)
            .ToListAsync(ct);

        return rows.Select(r => new OrderSummaryResponse(r.Id, r.EventId, r.Title, r.StartsAtUtc, r.Status.ToString(),
            r.Total, r.Currency, r.Tickets, r.CreatedAtUtc, r.ExpiresAtUtc)).ToList();
    }

    public async Task<IReadOnlyList<Order>> GetSquadAsync(string squadCode, CancellationToken ct) =>
        await db.Orders.Where(o => o.SquadCode == squadCode)
            .OrderBy(o => o.SquadPoolOrderId != null).ThenBy(o => o.CreatedAtUtc)
            .ToListAsync(ct);
}

internal sealed class TicketRepository(AppDbContext db) : ITicketRepository
{
    public void AddRange(IEnumerable<Ticket> tickets) => db.Tickets.AddRange(tickets);

    public Task<Ticket?> GetByIdAsync(Guid ticketId, CancellationToken ct) =>
        db.Tickets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == ticketId, ct);

    public Task<Ticket?> GetByCodeAsync(Guid eventId, string code, CancellationToken ct) =>
        db.Tickets.AsNoTracking().SingleOrDefaultAsync(t => t.EventId == eventId && t.Code == code, ct);

    public async Task<IReadOnlyList<Ticket>> GetForOrderAsync(Guid orderId, CancellationToken ct) =>
        await db.Tickets.AsNoTracking().Where(t => t.OrderId == orderId).ToListAsync(ct);

    public async Task<IReadOnlyList<TicketResponse>> ListForUserAsync(Guid userId, CancellationToken ct)
    {
        var rows = await (
                from t in db.Tickets.AsNoTracking()
                join e in db.Events.AsNoTracking() on t.EventId equals e.Id
                where t.HolderUserId == userId
                orderby e.StartsAtUtc, t.SeatLabel
                select new
                {
                    t, e.Title, e.Venue, e.StartsAtUtc, e.RequireNamedTickets, e.AdmissionType,
                    From = db.Users.Where(u => u.Id == t.ReceivedFromUserId).Select(u => u.FullName).FirstOrDefault(),
                    Bought = db.Orders.Any(o => o.Id == t.OrderId && o.UserId == t.HolderUserId)
                })
            .ToListAsync(ct);

        return rows.Select(r => new TicketResponse(r.t.Id, r.t.OrderId, r.t.EventId, r.Title, r.Venue, r.StartsAtUtc,
            r.t.TierName, r.t.SeatLabel, r.t.Code, r.t.Status.ToString(), r.t.CheckedInAtUtc,
            r.t.ResoldAtUtc != null, r.t.ResaleOrderId != null,
            ShareOpen: r.t.ShareTokenHash != null,
            ReceivedFrom: r.From?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
            CanResell: r.Bought,
            GuestName: r.t.GuestName,
            NameRequired: r.RequireNamedTickets,
            NameLocked: r.RequireNamedTickets && DateTime.UtcNow >= r.StartsAtUtc - Event.NameChangeCutoff || DateTime.UtcNow >= r.StartsAtUtc,
            AdmissionType: r.AdmissionType.ToString())).ToList();
    }

    // UPDATE tickets SET "Status" = 'CheckedIn', ... WHERE "EventId" = @e AND "Code" = @c AND "Status" = 'Valid'
    public async Task<bool> TryCheckInAsync(Guid eventId, string code, Guid staffUserId, DateTime nowUtc, CancellationToken ct) =>
        await db.Tickets
            .Where(t => t.EventId == eventId && t.Code == code && t.Status == TicketStatus.Valid)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, TicketStatus.CheckedIn)
                .SetProperty(t => t.CheckedInAtUtc, nowUtc)
                .SetProperty(t => t.CheckedInByUserId, staffUserId), ct) == 1;

    public Task<int> VoidForOrderAsync(Guid orderId, CancellationToken ct) =>
        db.Tickets.Where(t => t.OrderId == orderId && (t.Status == TicketStatus.Valid || t.Status == TicketStatus.Listed))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Void), ct);

    public Task<Ticket?> GetByShareTokenHashAsync(string tokenHash, CancellationToken ct) =>
        db.Tickets.SingleOrDefaultAsync(t => t.ShareTokenHash == tokenHash, ct);

    public Task<Ticket?> GetTrackedAsync(Guid ticketId, CancellationToken ct) =>
        db.Tickets.SingleOrDefaultAsync(t => t.Id == ticketId, ct);

    // Oldest listing first: whoever listed first gets their money back first.
    public Task<Ticket?> GetNextListingAsync(Guid eventId, Guid tierId, Guid excludeHolderUserId, CancellationToken ct) =>
        db.Tickets
            .Where(t => t.EventId == eventId && t.TierId == tierId && t.Status == TicketStatus.Listed &&
                        t.ResaleOrderId == null && t.HolderUserId != excludeHolderUserId)
            .OrderBy(t => t.ListedAtUtc).ThenBy(t => t.Id)
            .FirstOrDefaultAsync(ct);

    public async Task<Dictionary<Guid, int>> CountListingsAsync(Guid eventId, CancellationToken ct) =>
        await db.Tickets.AsNoTracking()
            .Where(t => t.EventId == eventId && t.Status == TicketStatus.Listed && t.ResaleOrderId == null)
            .GroupBy(t => t.TierId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    public async Task<IReadOnlyList<Guid>> GetPayoutsDueAsync(int max, CancellationToken ct) =>
        await db.Tickets.AsNoTracking()
            .Where(t => t.ResoldAtUtc != null && t.SellerPaidOutAtUtc == null && t.SellerPayoutStartedAtUtc == null)
            .OrderBy(t => t.ResoldAtUtc).Select(t => t.Id).Take(max)
            .ToListAsync(ct);
}

internal sealed class WaitlistRepository(AppDbContext db) : IWaitlistRepository
{
    public void Add(WaitlistEntry entry) => db.WaitlistEntries.Add(entry);

    public Task<WaitlistEntry?> GetByIdAsync(Guid entryId, CancellationToken ct) =>
        db.WaitlistEntries.SingleOrDefaultAsync(w => w.Id == entryId, ct);

    public Task<WaitlistEntry?> GetByOfferOrderIdAsync(Guid orderId, CancellationToken ct) =>
        db.WaitlistEntries.SingleOrDefaultAsync(w => w.OfferOrderId == orderId, ct);

    public Task<bool> HasActiveEntryAsync(Guid userId, Guid tierId, CancellationToken ct) =>
        db.WaitlistEntries.AnyAsync(w => w.UserId == userId && w.TierId == tierId &&
            (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered), ct);

    // First come, first served - but skip anyone asking for more tickets than just came back.
    public Task<WaitlistEntry?> GetNextWaitingAsync(Guid tierId, int maxQuantity, CancellationToken ct) =>
        db.WaitlistEntries
            .Where(w => w.TierId == tierId && w.Status == WaitlistStatus.Waiting && w.Quantity <= maxQuantity)
            .OrderBy(w => w.JoinedAtUtc).ThenBy(w => w.Id)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<WaitlistEntry>> GetActiveForEventAsync(Guid eventId, CancellationToken ct) =>
        await db.WaitlistEntries
            .Where(w => w.EventId == eventId && (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<WaitlistEntryResponse>> ListForUserAsync(Guid userId, CancellationToken ct)
    {
        var rows = await (
                from w in db.WaitlistEntries.AsNoTracking()
                join e in db.Events.AsNoTracking() on w.EventId equals e.Id
                join t in db.TicketTiers.AsNoTracking() on w.TierId equals t.Id
                where w.UserId == userId
                orderby w.JoinedAtUtc descending
                select new
                {
                    w, e.Title, TierName = t.Name,
                    // My place in the queue = waiting people for the same tier who joined before me, + 1.
                    Ahead = db.WaitlistEntries.Count(o => o.TierId == w.TierId && o.Status == WaitlistStatus.Waiting &&
                        o.JoinedAtUtc < w.JoinedAtUtc)
                })
            .ToListAsync(ct);

        return rows.Select(r => new WaitlistEntryResponse(r.w.Id, r.w.EventId, r.Title, r.w.TierId, r.TierName, r.w.Quantity,
            r.w.Status.ToString(), r.w.Status == WaitlistStatus.Waiting ? r.Ahead + 1 : null,
            r.w.JoinedAtUtc, r.w.OfferExpiresAtUtc, r.w.OfferOrderId)).ToList();
    }
}

/// <summary>Builds safe ILIKE patterns: the user's %, _ and \ are matched literally.</summary>
internal static class Like
{
    public const string Escape = @"\";
    private static string Quote(string text) => text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
    public static string Contains(string text) => "%" + Quote(text) + "%";
    public static string Exact(string text) => Quote(text);
}
