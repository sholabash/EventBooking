using EventBooking.Application.Abstractions;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Community;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Partners;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace EventBooking.Infrastructure.Persistence.Repositories;

internal sealed class CommunityRepository(AppDbContext db) : ICommunityRepository
{
    // ---------------- Follow + chat ----------------

    public Task<EventFollow?> GetFollowAsync(Guid seriesId, Guid userId, CancellationToken ct) =>
        db.EventFollows.SingleOrDefaultAsync(f => f.SeriesId == seriesId && f.UserId == userId, ct);

    public void AddFollow(EventFollow follow) => db.EventFollows.Add(follow);

    public void RemoveFollow(EventFollow follow) => db.EventFollows.Remove(follow);

    public Task<int> CountFollowersAsync(Guid seriesId, CancellationToken ct) =>
        db.EventFollows.CountAsync(f => f.SeriesId == seriesId, ct);

    public Task<bool> HasTicketInSeriesAsync(Guid seriesId, Guid userId, CancellationToken ct) =>
        (from t in db.Tickets
         join e in db.Events on t.EventId equals e.Id
         where e.SeriesId == seriesId && t.HolderUserId == userId && t.Status != TicketStatus.Void
         select t.Id).AnyAsync(ct);

    public Task<int> CountMembersAsync(Guid seriesId, CancellationToken ct)
    {
        var followers = db.EventFollows.Where(f => f.SeriesId == seriesId).Select(f => f.UserId);
        var holders =
            from t in db.Tickets
            join e in db.Events on t.EventId equals e.Id
            where e.SeriesId == seriesId && t.Status != TicketStatus.Void
            select t.HolderUserId;
        return followers.Union(holders).CountAsync(ct); // UNION removes duplicates
    }

    public void AddMessage(ChatMessage message) => db.ChatMessages.Add(message);

    public Task<ChatMessage?> GetMessageAsync(Guid messageId, CancellationToken ct) =>
        db.ChatMessages.SingleOrDefaultAsync(m => m.Id == messageId, ct);

    public Task<DateTime?> GetLastMessageTimeAsync(Guid seriesId, Guid userId, CancellationToken ct) =>
        db.ChatMessages.Where(m => m.SeriesId == seriesId && m.UserId == userId)
            .MaxAsync(m => (DateTime?)m.SentAtUtc, ct);

    public async Task<IReadOnlyList<ChatMessageResponse>> GetMessagesAsync(Guid seriesId, Guid organizerId, Guid? viewerId,
        DateTime? afterUtc, int max, CancellationToken ct)
    {
        var query = db.ChatMessages.AsNoTracking().Where(m => m.SeriesId == seriesId);
        if (afterUtc is { } after)
            query = query.Where(m => m.SentAtUtc > after);

        var rows = await (
                from m in query
                join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                orderby m.SentAtUtc descending
                select new { m.Id, m.UserId, u.FullName, m.Body, m.DeletedAtUtc, m.SentAtUtc })
            .Take(max)
            .ToListAsync(ct);

        return rows
            .OrderBy(r => r.SentAtUtc)
            .Select(r => new ChatMessageResponse(
                r.Id,
                r.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Guest",
                r.UserId == organizerId,
                r.UserId == viewerId,
                r.DeletedAtUtc is null ? r.Body : null,
                r.DeletedAtUtc is not null,
                r.SentAtUtc))
            .ToList();
    }

    // ---------------- Photos ----------------

    public async Task<IReadOnlyList<Guid>> GetPhotoIdsAsync(Guid eventId, CancellationToken ct) =>
        await db.EventPhotos.AsNoTracking().Where(p => p.EventId == eventId)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.UploadedAtUtc).Select(p => p.Id).ToListAsync(ct);

    public Task<EventPhoto?> GetPhotoAsync(Guid eventId, Guid photoId, CancellationToken ct) =>
        db.EventPhotos.SingleOrDefaultAsync(p => p.EventId == eventId && p.Id == photoId, ct);

    public void AddPhoto(EventPhoto photo) => db.EventPhotos.Add(photo);

    public void RemovePhoto(EventPhoto photo) => db.EventPhotos.Remove(photo);

    // ---------------- Partner API keys ----------------

    public void AddApiKey(ApiKey key) => db.ApiKeys.Add(key);

    public Task<ApiKey?> GetApiKeyAsync(Guid keyId, CancellationToken ct) =>
        db.ApiKeys.SingleOrDefaultAsync(k => k.Id == keyId, ct);

    public Task<ApiKey?> GetApiKeyByHashAsync(string keyHash, CancellationToken ct) =>
        db.ApiKeys.SingleOrDefaultAsync(k => k.KeyHash == keyHash, ct);

    public async Task<IReadOnlyList<ApiKey>> GetApiKeysAsync(Guid organizerId, CancellationToken ct) =>
        await db.ApiKeys.AsNoTracking().Where(k => k.OrganizerId == organizerId)
            .OrderByDescending(k => k.CreatedAtUtc).ToListAsync(ct);

    // ---------------- Referrals ----------------

    public Task<User?> GetUserByReferralCodeAsync(string code, CancellationToken ct) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.ReferralCode == code, ct);

    public async Task<IReadOnlyList<(string FullName, DateTime JoinedAtUtc, int Events, decimal Revenue)>> GetReferredHostsAsync(
        Guid referrerId, CancellationToken ct)
    {
        var rows = await db.Users.AsNoTracking()
            .Where(u => u.ReferredByUserId == referrerId)
            .OrderByDescending(u => u.CreatedAtUtc)
            .Select(u => new
            {
                u.FullName,
                u.CreatedAtUtc,
                Events = db.Events.Count(e => e.OrganizerId == u.Id),
                // Ticket revenue of the host's events: paid orders, not resale (that money isn't new).
                Revenue = (from o in db.Orders
                           join e in db.Events on o.EventId equals e.Id
                           where e.OrganizerId == u.Id && o.Status == OrderStatus.Paid && o.ResaleTicketId == null
                           select (decimal?)o.Total).Sum() ?? 0m
            })
            .Take(200)
            .ToListAsync(ct);

        return rows.Select(r => (r.FullName, r.CreatedAtUtc, r.Events, r.Revenue)).ToList();
    }
}
