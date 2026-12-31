using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using EventBooking.Application.Abstractions;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Events;

namespace EventBooking.Application.Services;

/// <summary>
/// Search-engine content for public pages (home, events, Lagos landing pages) and the sitemap.
/// The site is a Blazor WebAssembly app, so without this Google mostly sees "Loading…".
/// The edge function on the website asks for this and adds it to the HTML it sends.
/// </summary>
public sealed class SeoService(
    IEventRepository events,
    ICommunityRepository community,
    TimeProvider time)
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");
    private static readonly TimeSpan Lagos = TimeSpan.FromHours(1); // West Africa Time, no daylight saving

    /// <param name="path">The page's path, e.g. "/", "/events/{id}/{slug}" or "/lagos/concerts".</param>
    /// <param name="webBase">The website's address, e.g. "https://bash-event.netlify.app".</param>
    /// <param name="apiBase">This API's address (photos are served from here).</param>
    public async Task<SeoPageResponse?> GetPageAsync(string path, string webBase, string apiBase, CancellationToken ct)
    {
        var parts = (path ?? "/").Split('?')[0].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
            return await HomeAsync(webBase, ct);
        if (parts[0] == "events" && parts.Length >= 2 && Guid.TryParse(parts[1], out var eventId))
            return await EventAsync(eventId, webBase, apiBase, ct);
        if (parts[0] == "lagos" && parts.Length == 2 && LandingPages.Find(parts[1]) is { } topic)
            return await LandingAsync(topic, webBase, ct);

        return null;
    }

    // ---------------- Pages ----------------

    private async Task<SeoPageResponse> HomeAsync(string web, CancellationToken ct)
    {
        var upcoming = await UpcomingAsync(null, null, 24, ct);
        var body = new StringBuilder()
            .Append("<main class=\"seo\"><h1>Event tickets in Lagos. Go together, pay separately.</h1>")
            .Append("<p>Pick tickets for the whole squad and share one link. Everyone claims a seat and pays for their own. The price you see is the price you pay.</p>")
            .Append(EventList(upcoming, web))
            .Append("<h2>Browse</h2>").Append(TopicLinks(web))
            .Append("</main>");

        return new SeoPageResponse(
            "Bash Event: event tickets in Lagos. Go together, pay separately.",
            "Buy tickets for concerts, parties, comedy and tech events in Lagos. Hold tickets for your friends and everyone pays their own share. All-in prices, fair resale.",
            web + "/", null, OrganizationJsonLd(web), body.ToString());
    }

    private async Task<SeoPageResponse?> EventAsync(Guid id, string web, string api, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(id, ct);
        if (ev is null || ev.Status == EventStatus.Draft)
            return null;

        var url = $"{web}/{EventSlug.Path(ev.Id, ev.Title, ev.City, ev.StartsAtUtc)}";
        if (ev.IsPrivate) // invite-only: a link preview for WhatsApp, but nothing for search engines
            return new SeoPageResponse($"{ev.Title} | Bash Event", $"You're invited: {ev.Title}, {Local(ev.StartsAtUtc).ToString("d MMM yyyy", En)}.",
                url, null, null, "", NoIndex: true);
        var photos = await community.GetPhotoIdsAsync(ev.Id, ct);
        var image = photos.Count > 0 ? $"{api}/api/events/{ev.Id}/photos/{photos[0]}" : null;
        var when = Local(ev.StartsAtUtc).ToString("ddd d MMM yyyy, h:mm tt", En);
        var tiers = ev.Tiers.OrderBy(t => t.SortOrder).ToList();
        var from = tiers.Count > 0 ? tiers.Min(t => t.Price) : (decimal?)null;

        var description = Trim(
            $"{ev.Title} at {ev.Venue}, {ev.City} on {when}." +
            (from is { } p ? (p == 0 ? " Free entry." : $" Tickets from {Naira(p)}, all-in.") : "") +
            " Buy for your squad and split the payment on Bash Event.", 300);

        var body = new StringBuilder()
            .Append("<main class=\"seo\"><article>")
            .Append($"<h1>{H(ev.Title)}</h1>")
            .Append($"<p><time datetime=\"{Iso(ev.StartsAtUtc)}\">{H(when)}</time> at {H(ev.Venue)}, {H(ev.City)}</p>")
            .Append(ev.Status == EventStatus.Cancelled ? "<p><strong>This event has been cancelled.</strong></p>" : "")
            .Append(string.IsNullOrWhiteSpace(ev.Description) ? "" : $"<p>{H(ev.Description).Replace("\n", "<br>")}</p>");

        if (!string.IsNullOrWhiteSpace(ev.WhatToExpect))
        {
            body.Append("<h2>What to expect</h2><ul>");
            foreach (var line in ev.WhatToExpect.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                body.Append($"<li>{H(line.TrimStart('-', '*', ' '))}</li>");
            body.Append("</ul>");
        }

        if (tiers.Count > 0)
        {
            body.Append("<h2>Tickets</h2><ul>");
            foreach (var t in tiers)
                body.Append($"<li>{H(t.Name)}: {(t.Price == 0 ? "Free" : Naira(t.Price))}{(t.Available <= 0 ? " (sold out)" : "")}</li>");
            body.Append("</ul>");
        }
        body.Append($"<p><a href=\"{H(url)}\">Get tickets on Bash Event</a></p></article>")
            .Append("<h2>More in Lagos</h2>").Append(TopicLinks(web)).Append("</main>");

        return new SeoPageResponse($"{ev.Title} – {ev.Venue}, {ev.City}, {Local(ev.StartsAtUtc).ToString("d MMM yyyy", En)} | Bash Event",
            description, url, image, EventJsonLd(ev, url, image, web), body.ToString());
    }

    private async Task<SeoPageResponse> LandingAsync(LandingPages.Topic topic, string web, CancellationToken ct)
    {
        var list = await UpcomingAsync(topic.Category, topic.When, 50, ct);
        var body = new StringBuilder()
            .Append($"<main class=\"seo\"><h1>{H(topic.Title)}</h1><p>{H(topic.Description)}</p>")
            .Append(list.Count == 0 ? "<p>No events listed right now. Check back soon.</p>" : EventList(list, web))
            .Append("<h2>More in Lagos</h2>").Append(TopicLinks(web)).Append("</main>");

        return new SeoPageResponse($"{topic.Title} | Bash Event", topic.Description, $"{web}/lagos/{topic.Slug}", null, null, body.ToString());
    }

    // ---------------- Sitemap ----------------

    public async Task<string> GetSitemapAsync(string web, CancellationToken ct)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
        void Url(string loc, string freq, string priority) =>
            sb.Append($"  <url><loc>{WebUtility.HtmlEncode(loc)}</loc><changefreq>{freq}</changefreq><priority>{priority}</priority></url>\n");

        Url(web + "/", "daily", "1.0");
        foreach (var t in LandingPages.All) Url($"{web}/lagos/{t.Slug}", "daily", "0.8");
        foreach (var e in await UpcomingAsync(null, null, 1000, ct))
            Url($"{web}/{EventSlug.Path(e.Id, e.Title, e.City, e.StartsAtUtc)}", "daily", "0.9");
        foreach (var p in new[] { "privacy", "terms" }) Url($"{web}/{p}", "yearly", "0.2");

        return sb.Append("</urlset>\n").ToString();
    }

    // ---------------- Helpers ----------------

    private async Task<List<EventSummaryResponse>> UpcomingAsync(string? category, string? when, int max, CancellationToken ct)
    {
        EventCategory? cat = category is not null && Enum.TryParse<EventCategory>(category, out var c) ? c : null;
        var now = Now;
        DateTime? before = when == "week" ? now.AddDays(7) : null;
        var all = new List<EventSummaryResponse>();
        for (var page = 1; all.Count < max && page <= 40; page++)
        {
            var result = await events.SearchPublishedAsync(null, null, cat, now, before, false, page, 50, ct);
            all.AddRange(result.Items);
            if (page * 50 >= result.TotalCount) break;
        }
        return all.Take(max).ToList();
    }

    private static string EventList(IEnumerable<EventSummaryResponse> list, string web)
    {
        var sb = new StringBuilder("<ul class=\"seo-events\">");
        foreach (var e in list)
            sb.Append($"<li><a href=\"{H($"{web}/{EventSlug.Path(e.Id, e.Title, e.City, e.StartsAtUtc)}")}\">{H(e.Title)}</a> – ")
              .Append($"{H(Local(e.StartsAtUtc).ToString("ddd d MMM, h:mm tt", En))}, {H(e.Venue)}")
              .Append(e.FromPrice is { } p ? (p == 0 ? ", free" : $", from {Naira(p)}") : "")
              .Append("</li>");
        return sb.Append("</ul>").ToString();
    }

    private static string TopicLinks(string web) =>
        "<ul class=\"seo-topics\">" + string.Concat(LandingPages.All.Select(t => $"<li><a href=\"{H($"{web}/lagos/{t.Slug}")}\">{H(t.Title)}</a></li>")) + "</ul>";

    /// <summary>Google's Event structured data: required name, startDate, location (name + address); recommended extras.</summary>
    private static string EventJsonLd(Event ev, string url, string? image, string web)
    {
        var tiers = ev.Tiers.OrderBy(t => t.SortOrder).ToList();
        var data = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Event",
            ["name"] = ev.Title,
            ["description"] = Trim(string.IsNullOrWhiteSpace(ev.Description) ? ev.Title : ev.Description, 500),
            ["startDate"] = Iso(ev.StartsAtUtc),
            ["endDate"] = Iso(ev.EndsAtUtc),
            ["eventStatus"] = ev.Status == EventStatus.Cancelled ? "https://schema.org/EventCancelled" : "https://schema.org/EventScheduled",
            ["eventAttendanceMode"] = "https://schema.org/OfflineEventAttendanceMode",
            ["location"] = new Dictionary<string, object?>
            {
                ["@type"] = "Place",
                ["name"] = ev.Venue,
                ["address"] = new Dictionary<string, object?>
                {
                    ["@type"] = "PostalAddress",
                    ["streetAddress"] = ev.Venue,
                    ["addressLocality"] = ev.City,
                    ["addressCountry"] = "NG"
                }
            },
            ["organizer"] = new Dictionary<string, object?> { ["@type"] = "Organization", ["name"] = "Bash Event", ["url"] = web },
            ["url"] = url
        };
        if (image is not null) data["image"] = new[] { image };
        if (tiers.Count > 0)
            data["offers"] = tiers.Select(t => new Dictionary<string, object?>
            {
                ["@type"] = "Offer",
                ["name"] = t.Name,
                ["price"] = t.Price,
                ["priceCurrency"] = ev.Currency,
                ["availability"] = t.Available > 0 ? "https://schema.org/InStock" : "https://schema.org/SoldOut",
                ["url"] = url,
                ["validFrom"] = Iso(ev.PublishedAtUtc ?? ev.CreatedAtUtc)
            }).ToList();

        return JsonSerializer.Serialize(data);
    }

    private static string OrganizationJsonLd(string web) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["@context"] = "https://schema.org",
        ["@type"] = "Organization",
        ["name"] = "Bash Event",
        ["url"] = web,
        ["logo"] = web + "/img/logo.svg"
    });

    private static DateTimeOffset Local(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(Lagos);
    private static string Iso(DateTime utc) => Local(utc).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    private static string Naira(decimal amount) => "₦" + amount.ToString("N0", CultureInfo.InvariantCulture);
    private static string H(string? text) => WebUtility.HtmlEncode(text ?? "");
    private static string Trim(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
