using EventBooking.Application;
using EventBooking.Application.Abstractions;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace EventBooking.Infrastructure.Persistence.Repositories;

/// <summary>Read-only queries for the admin backend. Everything is AsNoTracking and paged.</summary>
internal sealed class AdminQueries(AppDbContext db) : IAdminQueries
{
    public async Task<AdminOverviewResponse> GetOverviewAsync(DateTime nowUtc, BookingSettings settings, CancellationToken ct)
    {
        var weekAgo = nowUtc.AddDays(-7);
        var since = nowUtc.Date.AddDays(-13);

        var users = await db.Users.CountAsync(ct);
        var newUsers = await db.Users.CountAsync(u => u.CreatedAtUtc >= weekAgo, ct);
        var admins = await db.Users.CountAsync(u => u.Role == UserRole.Admin, ct);
        var suspended = await db.Users.CountAsync(u => u.SuspendedAtUtc != null, ct);

        var events = await db.Events.CountAsync(ct);
        var upcoming = await db.Events.CountAsync(e => e.Status == EventStatus.Published && e.StartsAtUtc > nowUtc, ct);

        var ticketsSold = await db.Tickets.CountAsync(t => t.Status != TicketStatus.Void, ct);
        var paidOrders = await db.Orders.CountAsync(o => o.Status == OrderStatus.Paid, ct);
        // Resale purchases replace money the seller got back, so they aren't counted as new revenue.
        var revenue = await db.Orders.Where(o => o.Status == OrderStatus.Paid && o.ResaleTicketId == null)
            .SumAsync(o => (decimal?)o.Total, ct) ?? 0m;
        var paidTickets = await (
                from l in db.OrderLines
                join o in db.Orders on l.OrderId equals o.Id
                where o.Status == OrderStatus.Paid && o.ResaleTicketId == null && l.UnitPrice > 0
                select (int?)l.Quantity).SumAsync(ct) ?? 0;
        var refunded = await db.Orders.Where(o => o.Status == OrderStatus.Refunded)
            .SumAsync(o => (decimal?)o.Total, ct) ?? 0m;

        var payoutsWaiting = await db.Tickets.CountAsync(t => t.ResoldAtUtc != null && t.SellerPaidOutAtUtc == null, ct);
        var stuckBefore = nowUtc.AddMinutes(-10);
        var payoutsStuck = await db.Tickets.CountAsync(t => t.ResoldAtUtc != null && t.SellerPaidOutAtUtc == null &&
            (t.SellerPayoutStartedAtUtc != null ? t.SellerPayoutStartedAtUtc < stuckBefore : t.ResoldAtUtc < stuckBefore), ct);
        var messages = await db.ChatMessages.CountAsync(m => m.SentAtUtc >= weekAgo, ct);

        var signups = await db.Users.Where(u => u.CreatedAtUtc >= since)
            .GroupBy(u => u.CreatedAtUtc.Date).Select(g => new { Day = g.Key, Count = g.Count() }).ToListAsync(ct);
        var tickets = await db.Tickets.Where(t => t.IssuedAtUtc >= since)
            .GroupBy(t => t.IssuedAtUtc.Date).Select(g => new { Day = g.Key, Count = g.Count() }).ToListAsync(ct);

        List<DailyCount> Days(IEnumerable<(DateTime Day, int Count)> rows)
        {
            var map = rows.ToDictionary(r => r.Day.Date, r => r.Count);
            return Enumerable.Range(0, 14).Select(i => since.AddDays(i))
                .Select(d => new DailyCount(d, map.GetValueOrDefault(d))).ToList();
        }

        return new AdminOverviewResponse(users, newUsers, admins, suspended, events, upcoming, ticketsSold, paidOrders,
            revenue, refunded, settings.ServiceFeePercent, Fees.Service(revenue, paidTickets, settings),
            payoutsWaiting, payoutsStuck, messages,
            Days(signups.Select(s => (s.Day, s.Count))), Days(tickets.Select(t => (t.Day, t.Count))));
    }

    // ---------------- Users ----------------

    public async Task<PagedResult<AdminUserResponse>> SearchUsersAsync(string? search, string? filter, int page, int pageSize, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        if (search is not null)
        {
            var pattern = Like.Contains(search);
            query = query.Where(u => EF.Functions.ILike(u.FullName, pattern, Like.Escape) || EF.Functions.ILike(u.Email, pattern, Like.Escape));
        }
        query = filter?.ToLowerInvariant() switch
        {
            "admins" => query.Where(u => u.Role == UserRole.Admin),
            "suspended" => query.Where(u => u.SuspendedAtUtc != null),
            "google" => query.Where(u => u.GoogleSubject != null),
            _ => query
        };

        var total = await query.CountAsync(ct);
        var rows = await Project(query.OrderByDescending(u => u.CreatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize), ct);
        return new PagedResult<AdminUserResponse>(rows, page, pageSize, total);
    }

    public async Task<AdminUserResponse?> GetUserAsync(Guid userId, CancellationToken ct) =>
        (await Project(db.Users.AsNoTracking().Where(u => u.Id == userId), ct)).SingleOrDefault();

    private async Task<List<AdminUserResponse>> Project(IQueryable<User> query, CancellationToken ct)
    {
        var rows = await query.Select(u => new
            {
                u.Id, u.FullName, u.Email, u.Role, u.CreatedAtUtc, u.SuspendedAtUtc, u.GoogleSubject, u.PasswordHash,
                Events = db.Events.Count(e => e.OrganizerId == u.Id),
                PaidOrders = db.Orders.Count(o => o.UserId == u.Id && o.Status == OrderStatus.Paid)
            })
            .ToListAsync(ct);

        return rows.Select(r => new AdminUserResponse(r.Id, r.FullName, r.Email, r.Role.ToString(), r.CreatedAtUtc,
            r.SuspendedAtUtc != null, r.GoogleSubject != null, !string.IsNullOrEmpty(r.PasswordHash), r.Events, r.PaidOrders)).ToList();
    }

    // ---------------- Events ----------------

    public async Task<PagedResult<AdminEventResponse>> SearchEventsAsync(string? search, string? status, int page, int pageSize, CancellationToken ct)
    {
        var query = db.Events.AsNoTracking();
        if (search is not null)
        {
            var pattern = Like.Contains(search);
            query = query.Where(e => EF.Functions.ILike(e.Title, pattern, Like.Escape) || EF.Functions.ILike(e.Venue, pattern, Like.Escape)
                                     || EF.Functions.ILike(e.City, pattern, Like.Escape));
        }
        if (status is not null)
        {
            if (status.Equals("Featured", StringComparison.OrdinalIgnoreCase))
                query = query.Where(e => e.IsFeatured);
            else if (Enum.TryParse<EventStatus>(status, true, out var s))
                query = query.Where(e => e.Status == s);
        }

        var total = await query.CountAsync(ct);
        var rows = await (
                from e in query.OrderByDescending(e => e.CreatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize)
                join u in db.Users.AsNoTracking() on e.OrganizerId equals u.Id
                select new
                {
                    e.Id, e.Title, e.Venue, e.City, e.StartsAtUtc, e.SeatingMode, e.Status, e.Currency, e.Category, e.IsFeatured,
                    FromPrice = e.Tiers.Min(t => (decimal?)t.Price),
                    SoldOut = e.Tiers.Any() && e.Tiers.All(t => t.Capacity - t.Sold - t.Held <= 0),
                    Left = e.Tiers.Sum(t => (int?)(t.Capacity - t.Sold - t.Held)) ?? 0,
                    Capacity = e.Tiers.Sum(t => (int?)t.Capacity) ?? 0,
                    Sold = e.Tiers.Sum(t => (int?)t.Sold) ?? 0,
                    OrganizerName = u.FullName,
                    OrganizerEmail = u.Email,
                    Revenue = db.Orders.Where(o => o.EventId == e.Id && o.Status == OrderStatus.Paid && o.ResaleTicketId == null)
                        .Sum(o => (decimal?)o.Total) ?? 0m
                })
            .ToListAsync(ct);

        var items = rows.Select(r => new AdminEventResponse(
            new EventSummaryResponse(r.Id, r.Title, r.Venue, r.City, r.StartsAtUtc, r.SeatingMode.ToString(), r.Status.ToString(),
                r.Currency, r.FromPrice, r.SoldOut, r.Category.ToString(), Math.Max(0, r.Left), r.Capacity, null, r.Sold, r.IsFeatured),
            r.OrganizerName, r.OrganizerEmail, r.Revenue)).ToList();
        return new PagedResult<AdminEventResponse>(items, page, pageSize, total);
    }

    // ---------------- Orders + payouts ----------------

    public async Task<PagedResult<AdminOrderResponse>> SearchOrdersAsync(string? search, string? status, int page, int pageSize, CancellationToken ct)
    {
        var query =
            from o in db.Orders.AsNoTracking()
            join e in db.Events.AsNoTracking() on o.EventId equals e.Id
            join u in db.Users.AsNoTracking() on o.UserId equals u.Id
            select new { o, e.Title, u.FullName, u.Email };

        if (status is not null && Enum.TryParse<OrderStatus>(status, true, out var s))
            query = query.Where(x => x.o.Status == s);
        if (search is not null)
        {
            var pattern = Like.Contains(search);
            query = query.Where(x => EF.Functions.ILike(x.Title, pattern, Like.Escape) || EF.Functions.ILike(x.Email, pattern, Like.Escape)
                                     || EF.Functions.ILike(x.FullName, pattern, Like.Escape)
                                     || (x.o.PaymentReference != null && EF.Functions.ILike(x.o.PaymentReference, pattern, Like.Escape)));
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.o.CreatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

        var items = rows.Select(x => new AdminOrderResponse(x.o.Id, x.o.EventId, x.Title, x.FullName, x.Email, x.o.Status.ToString(),
            x.o.Total, x.o.Currency, x.o.CreatedAtUtc, x.o.PaymentReference, x.o.ResaleTicketId != null, x.o.SquadCode != null,
            x.o.IsComplimentary)).ToList();
        return new PagedResult<AdminOrderResponse>(items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<AdminPayoutResponse>> GetPayoutsAsync(DateTime nowUtc, CancellationToken ct)
    {
        var rows = await (
                from t in db.Tickets.AsNoTracking()
                join e in db.Events.AsNoTracking() on t.EventId equals e.Id
                join u in db.Users.AsNoTracking() on t.HolderUserId equals u.Id
                where t.ResoldAtUtc != null
                orderby t.SellerPaidOutAtUtc != null, t.ResoldAtUtc descending
                select new { t.Id, e.Title, u.Email, t.TierName, t.ResoldAtUtc, t.SellerPayoutStartedAtUtc, t.SellerPaidOutAtUtc })
            .Take(200)
            .ToListAsync(ct);

        return rows.Select(r => new AdminPayoutResponse(r.Id, r.Title, r.Email, r.TierName, r.ResoldAtUtc!.Value,
            r.SellerPaidOutAtUtc is not null ? "Paid out"
            : r.SellerPayoutStartedAtUtc is { } started && nowUtc - started > TimeSpan.FromMinutes(10) ? "Stuck - check the payment provider"
            : r.SellerPayoutStartedAtUtc is not null ? "Sending"
            : "Waiting (retried automatically)")).ToList();
    }

    // ---------------- Moderation ----------------

    // ---------------- Activity feed ----------------

    public async Task<PagedResult<AdminActivityResponse>> GetActivityAsync(string? area, string? search, bool importantOnly,
        int page, int pageSize, CancellationToken ct)
    {
        var query =
            from a in db.ActivityEntries.AsNoTracking()
            join u in db.Users.AsNoTracking() on a.ActorUserId equals (Guid?)u.Id into actors
            from u in actors.DefaultIfEmpty()
            join e in db.Events.AsNoTracking() on a.EventId equals (Guid?)e.Id into evs
            from e in evs.DefaultIfEmpty()
            select new { a, ActorName = u == null ? null : u.FullName, ActorEmail = u == null ? null : u.Email, EventTitle = e == null ? null : e.Title };

        if (area is not null && Enum.TryParse<EventBooking.Domain.Admin.ActivityArea>(area, ignoreCase: true, out var ar))
            query = query.Where(x => x.a.Area == ar);
        if (importantOnly)
            query = query.Where(x => x.a.Important);
        if (search is not null)
        {
            var pattern = Like.Contains(search);
            query = query.Where(x => EF.Functions.ILike(x.a.Summary, pattern, Like.Escape)
                                     || (x.ActorName != null && EF.Functions.ILike(x.ActorName, pattern, Like.Escape))
                                     || (x.ActorEmail != null && EF.Functions.ILike(x.ActorEmail, pattern, Like.Escape))
                                     || (x.EventTitle != null && EF.Functions.ILike(x.EventTitle, pattern, Like.Escape)));
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.a.AtUtc).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<AdminActivityResponse>(rows.Select(x => new AdminActivityResponse(
            x.a.Id, x.a.AtUtc, x.a.Area.ToString(), x.a.Action, x.a.Summary, x.a.Important,
            x.a.ActorUserId, x.ActorName, x.ActorEmail, x.a.EventId, x.EventTitle)).ToList(), page, pageSize, total);
    }

    public async Task<int> CountUnseenActivityAsync(Guid adminId, DateTime? seenAtUtc, CancellationToken ct)
    {
        var since = seenAtUtc ?? DateTime.UtcNow.AddDays(-7); // first time: the last week
        return await db.ActivityEntries.Where(a => a.AtUtc > since && a.ActorUserId != adminId).Take(100).CountAsync(ct) switch
        {
            > 99 => 99,
            var n => n
        };
    }

    public async Task<PagedResult<AdminMessageResponse>> GetMessagesAsync(string? search, int page, int pageSize, CancellationToken ct)
    {
        var query =
            from m in db.ChatMessages.AsNoTracking()
            join e in db.Events.AsNoTracking() on m.EventId equals e.Id
            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
            select new { m, e.Title, u.FullName, u.Email };

        if (search is not null)
        {
            var pattern = Like.Contains(search);
            query = query.Where(x => EF.Functions.ILike(x.m.Body, pattern, Like.Escape) || EF.Functions.ILike(x.Email, pattern, Like.Escape)
                                     || EF.Functions.ILike(x.Title, pattern, Like.Escape));
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.m.SentAtUtc).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var items = rows.Select(x => new AdminMessageResponse(x.m.Id, x.m.EventId, x.Title, x.FullName, x.Email,
            x.m.Body, x.m.DeletedAtUtc != null, x.m.SentAtUtc)).ToList();
        return new PagedResult<AdminMessageResponse>(items, page, pageSize, total);
    }
}
