using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Events;

namespace EventBooking.Application.Services;

/// <summary>Public browsing: anyone (even logged out) can list and view published events.</summary>
public sealed class CatalogService(IEventRepository events, ITicketRepository tickets, ICommunityRepository community,
    ICurrentUser currentUser, TimeProvider time)
{
    /// <param name="category">e.g. "Music"; null/empty/"All" = every category.</param>
    /// <param name="when">"week" = starting in the next 7 days; "hot" = best-selling first; anything else = soonest first.</param>
    public Task<PagedResult<EventSummaryResponse>> SearchAsync(string? search, string? city, int page, int pageSize, CancellationToken ct,
        string? category = null, string? when = null)
    {
        EventCategory? cat = null;
        if (!string.IsNullOrWhiteSpace(category) && !category.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<EventCategory>(category.Trim(), ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                throw new Domain.Common.DomainException($"Unknown category '{category}'.");
            cat = parsed;
        }

        var now = Now;
        DateTime? before = string.Equals(when?.Trim(), "week", StringComparison.OrdinalIgnoreCase) ? now.AddDays(7) : null;
        var hot = string.Equals(when?.Trim(), "hot", StringComparison.OrdinalIgnoreCase);
        var featured = string.Equals(when?.Trim(), "featured", StringComparison.OrdinalIgnoreCase);

        return events.SearchPublishedAsync(
            string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            string.IsNullOrWhiteSpace(city) ? null : city.Trim(),
            cat, now, before, hot, Math.Max(page, 1), Math.Clamp(pageSize, 1, 50), ct, featured);
    }

    /// <summary>The event, with its photos, follower count and fans' resale tickets per tier.</summary>
    public async Task<EventResponse> GetAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        var response = ev.ToResponse(Now);
        var listings = await tickets.CountListingsAsync(eventId, ct);

        return response with
        {
            Tiers = response.Tiers.Select(t => t with { ResaleAvailable = listings.GetValueOrDefault(t.Id) }).ToList(),
            PhotoIds = await community.GetPhotoIdsAsync(eventId, ct),
            Followers = await community.CountFollowersAsync(ev.SeriesId, ct)
        };
    }

    /// <summary>"Add to calendar": an iCalendar (.ics) file that Apple, Google and Outlook calendars all open.</summary>
    public async Task<string> GetCalendarFileAsync(Guid eventId, string eventPageUrl, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        static string Esc(string v) => v.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r", "").Replace("\n", "\\n");
        static string At(DateTime utc) => utc.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);

        var lines = new[]
        {
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Bash Event//EN", "CALSCALE:GREGORIAN", "METHOD:PUBLISH",
            "BEGIN:VEVENT",
            $"UID:{ev.Id}@bash-event",
            $"DTSTAMP:{At(Now)}",
            $"DTSTART:{At(ev.StartsAtUtc)}",
            $"DTEND:{At(ev.EndsAtUtc)}",
            $"SUMMARY:{Esc(ev.Title)}",
            $"LOCATION:{Esc($"{ev.Venue}, {ev.City}")}",
            $"DESCRIPTION:{Esc((ev.Description.Length > 500 ? ev.Description[..500] + "…" : ev.Description) + "\n\nTickets: " + eventPageUrl)}",
            $"URL:{eventPageUrl}",
            "END:VEVENT", "END:VCALENDAR"
        };
        return string.Join("\r\n", lines) + "\r\n";
    }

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
