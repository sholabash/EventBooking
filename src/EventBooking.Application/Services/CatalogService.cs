using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Events;

namespace EventBooking.Application.Services;

/// <summary>Public browsing: anyone (even logged out) can list and view published events.</summary>
public sealed class CatalogService(IEventRepository events, ICurrentUser currentUser, TimeProvider time)
{
    public Task<PagedResult<EventSummaryResponse>> SearchAsync(string? search, string? city, int page, int pageSize, CancellationToken ct) =>
        events.SearchPublishedAsync(
            string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            string.IsNullOrWhiteSpace(city) ? null : city.Trim(),
            Now, Math.Max(page, 1), Math.Clamp(pageSize, 1, 50), ct);

    public async Task<EventResponse> GetAsync(Guid eventId, CancellationToken ct) =>
        (await GetVisibleAsync(eventId, ct)).ToResponse(Now);

    public async Task<SeatMapResponse> GetSeatMapAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        var seats = await events.GetSeatsAsync(eventId, ct);
        return new SeatMapResponse(ev.Id,
            ev.Tiers.OrderBy(t => t.SortOrder).Select(t => t.ToResponse()).ToList(),
            seats.Select(s => s.ToResponse()).ToList());
    }

    /// <summary>Drafts are visible only to their organizer (and admins).</summary>
    private async Task<Event> GetVisibleAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct) ?? throw new NotFoundException("Event", eventId);
        var isOwner = currentUser.OptionalUserId == ev.OrganizerId || currentUser.IsAdmin;

        if (ev.Status == EventStatus.Draft && !isOwner)
            throw new NotFoundException("Event", eventId);

        return ev;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
