using EventBooking.Application.Abstractions;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Waitlist;
using Microsoft.EntityFrameworkCore;

namespace EventBooking.Infrastructure.Persistence.Repositories;

/// <summary>The organizer's numbers, added up by PostgreSQL (SUM / COUNT / GROUP BY).</summary>
internal sealed class DashboardQueries(AppDbContext db) : IDashboardQueries
{
    public async Task<EventDashboardResponse> GetDashboardAsync(Event ev, CancellationToken ct)
    {
        // Fresh counters (the tracked event may have been loaded before other requests changed them).
        var tiers = await db.TicketTiers.AsNoTracking().Where(t => t.EventId == ev.Id).OrderBy(t => t.SortOrder).ToListAsync(ct);

        // Revenue per tier from PAID orders: SUM(UnitPrice * Quantity) GROUP BY TierId
        var revenue = await (
                from l in db.OrderLines.AsNoTracking()
                join o in db.Orders.AsNoTracking() on l.OrderId equals o.Id
                // Resale purchases are excluded: that money replaces what the seller got back, it isn't new revenue.
                where o.EventId == ev.Id && o.Status == OrderStatus.Paid && o.ResaleTicketId == null
                group l by l.TierId into g
                select new { TierId = g.Key, Amount = g.Sum(x => x.UnitPrice * x.Quantity) })
            .ToDictionaryAsync(x => x.TierId, x => x.Amount, ct);

        var waiting = await db.WaitlistEntries.AsNoTracking()
            .Where(w => w.EventId == ev.Id && w.Status == WaitlistStatus.Waiting)
            .GroupBy(w => w.TierId)
            .Select(g => new { TierId = g.Key, People = g.Count() })
            .ToDictionaryAsync(x => x.TierId, x => x.People, ct);

        var refunded = await db.Orders.AsNoTracking()
            .Where(o => o.EventId == ev.Id && o.Status == OrderStatus.Refunded)
            .SumAsync(o => (decimal?)o.Total, ct) ?? 0m;

        var paidOrders = await db.Orders.CountAsync(o => o.EventId == ev.Id && o.Status == OrderStatus.Paid, ct);
        var checkedIn = await db.Tickets.CountAsync(t => t.EventId == ev.Id && t.Status == TicketStatus.CheckedIn, ct);
        var resold = await db.Tickets.CountAsync(t => t.EventId == ev.Id && t.ResoldAtUtc != null, ct);
        // Paid tickets (not resale, not free/comp): the ₦100-per-ticket part of our fee.
        var paidTickets = await (
                from l in db.OrderLines.AsNoTracking()
                join o in db.Orders.AsNoTracking() on l.OrderId equals o.Id
                where o.EventId == ev.Id && o.Status == OrderStatus.Paid && o.ResaleTicketId == null && l.UnitPrice > 0
                select (int?)l.Quantity).SumAsync(ct) ?? 0;
        var squadOrders = await db.Orders.CountAsync(o => o.EventId == ev.Id && o.SquadCode != null && o.Status == OrderStatus.Paid, ct);

        var tierRows = tiers.Select(t => new TierSalesResponse(
                t.Id, t.Name, t.Price, t.Capacity, t.Sold, t.Held, Math.Max(0, t.Available),
                revenue.GetValueOrDefault(t.Id), waiting.GetValueOrDefault(t.Id)))
            .ToList();

        return new EventDashboardResponse(ev.Id, ev.Title, ev.Status.ToString(), ev.Currency, ev.StartsAtUtc,
            tierRows.Sum(t => t.Sold), tierRows.Sum(t => t.Capacity), tierRows.Sum(t => t.Revenue), refunded,
            checkedIn, paidOrders, waiting.Values.Sum(), tierRows, ResoldTickets: resold, SquadOrders: squadOrders, PaidTickets: paidTickets);
    }

    public async Task<IReadOnlyList<HolderContact>> GetTicketHolderContactsAsync(Guid eventId, CancellationToken ct) =>
        await (from u in db.Users.AsNoTracking()
               where db.Tickets.Any(t => t.EventId == eventId && t.HolderUserId == u.Id &&
                                         (t.Status == TicketStatus.Valid || t.Status == TicketStatus.Listed))
               orderby u.Email
               select new HolderContact(u.Email, u.FullName))
            .ToListAsync(ct);

    public async Task<PagedResult<AttendeeResponse>> GetAttendeesAsync(Guid eventId, string? search, int page, int pageSize, CancellationToken ct)
    {
        var query =
            from t in db.Tickets.AsNoTracking()
            join u in db.Users.AsNoTracking() on t.HolderUserId equals u.Id
            where t.EventId == eventId && t.Status != TicketStatus.Void
            select new { t, u.FullName, u.Email };

        if (search is not null)
        {
            var pattern = Like.Contains(search);
            query = query.Where(x => EF.Functions.ILike(x.FullName, pattern, Like.Escape) || EF.Functions.ILike(x.Email, pattern, Like.Escape));
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.FullName).ThenBy(x => x.t.SeatLabel)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

        // Show only the last 4 characters of the code: enough to match a ticket, not enough to copy it.
        var items = rows.Select(x => new AttendeeResponse(x.FullName, x.Email, x.t.TierName, x.t.SeatLabel,
            x.t.Code[^4..], x.t.Status.ToString(), x.t.CheckedInAtUtc)).ToList();

        return new PagedResult<AttendeeResponse>(items, page, pageSize, total);
    }
}
