using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using EventBooking.Application.Abstractions;
using EventBooking.Application.DTOs;
using Microsoft.Extensions.Logging;

namespace EventBooking.Infrastructure.Discover;

/// <summary>"Discover" section of configuration.</summary>
public sealed class DiscoverSettings
{
    /// <summary>Free key from serpapi.com (250 searches/month). Empty = feature switched off.</summary>
    public string? SerpApiKey { get; set; }

    /// <summary>How long one city's results are reused before asking SerpApi again.</summary>
    public int CacheHours { get; set; } = 6;

    public bool Enabled => !string.IsNullOrWhiteSpace(SerpApiKey);
}

/// <summary>
/// Remembers each city's results for a few hours (singleton, shared by all requests).
/// With a 6-hour cache, one city costs at most 4 searches a day - well inside the free 250/month.
/// </summary>
public sealed class ExternalEventsCache
{
    private readonly ConcurrentDictionary<string, DiscoverResponse> _byCity = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGet(string city, TimeSpan maxAge, DateTime nowUtc, out DiscoverResponse? response)
    {
        if (_byCity.TryGetValue(city, out var found))
        {
            response = found;
            return found.FetchedAtUtc is { } at && nowUtc - at < maxAge;
        }

        response = null;
        return false;
    }

    public void Set(string city, DiscoverResponse response) => _byCity[city] = response;
}

/// <summary>
/// Calls SerpApi's Google Events engine:
///   GET https://serpapi.com/search.json?engine=google_events&amp;q=Events in Lagos&amp;api_key=...
/// and keeps only the fields the website needs.
/// </summary>
internal sealed class SerpApiEventsProvider(
    HttpClient http, DiscoverSettings settings, ExternalEventsCache cache, TimeProvider time, ILogger<SerpApiEventsProvider> logger)
    : IExternalEventsProvider
{
    public async Task<DiscoverResponse> GetAsync(string city, string? query, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        query = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

        // One cache entry per (city, words): repeating a search costs nothing.
        var cacheKey = $"{city}|{query}";
        if (cache.TryGet(cacheKey, TimeSpan.FromHours(settings.CacheHours), now, out var cached) && cached is not null)
            return cached;

        // What we'd type into Google: "Events in Lagos" or "concert events in Lagos".
        var googleQuery = query is null ? $"Events in {city}" : $"{query} events in {city}";
        var url = $"search.json?engine=google_events&q={Uri.EscapeDataString(googleQuery)}&api_key={Uri.EscapeDataString(settings.SerpApiKey!)}";

        try
        {
            using var response = await http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                // Never log the URL: it contains the API key.
                logger.LogWarning("SerpApi returned {Status} for city {City}", (int)response.StatusCode, city);
                return cached ?? Empty(city, query);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var events = body.TryGetProperty("events_results", out var results) && results.ValueKind == JsonValueKind.Array
                ? results.EnumerateArray().Select(Map).Where(e => e.Title.Length > 0).Take(12).ToList()
                : [];

            var fresh = new DiscoverResponse(true, city, events, now, query);
            cache.Set(cacheKey, fresh);
            return fresh;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // An outside service being down must never break our home page.
            logger.LogWarning(ex, "SerpApi request failed for city {City}", city);
            return cached ?? Empty(city, query);
        }
    }

    private static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static ExternalEventResponse Map(JsonElement e)
    {
        e.TryGetProperty("date", out var date);
        e.TryGetProperty("venue", out var venue);

        var address = e.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.Array
            ? string.Join(", ", a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()))
            : null;

        // Prefer a real ticket seller's link; fall back to the first link, then the event's own link.
        string? ticketLink = null, ticketSource = null;
        if (e.TryGetProperty("ticket_info", out var tickets) && tickets.ValueKind == JsonValueKind.Array)
        {
            var all = tickets.EnumerateArray().ToList();
            var best = all.FirstOrDefault(t => Str(t, "link_type") == "tickets");
            if (best.ValueKind != JsonValueKind.Object && all.Count > 0) best = all[0];
            ticketLink = Str(best, "link");
            ticketSource = Str(best, "source");
        }

        return new ExternalEventResponse(
            Title: Str(e, "title") ?? "",
            When: Str(date, "when"),
            StartDate: Str(date, "start_date"),
            Venue: Str(venue, "name"),
            Address: address,
            Link: SafeUrl(ticketLink ?? Str(e, "link")),
            TicketSource: ticketSource,
            Thumbnail: SafeUrl(Str(e, "thumbnail")));
    }

    /// <summary>Only http(s) links reach the browser (no "javascript:" tricks from third-party data).</summary>
    private static string? SafeUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            // Also escape quotes/brackets: the thumbnail goes into a CSS url('...') on the website.
            ? uri.AbsoluteUri.Replace("'", "%27").Replace("(", "%28").Replace(")", "%29")
            : null;

    private static DiscoverResponse Empty(string city, string? query) => new(true, city, [], null, query);
}

/// <summary>Used when no SerpApi key is set: the feature is simply off.</summary>
internal sealed class DisabledExternalEventsProvider : IExternalEventsProvider
{
    public Task<DiscoverResponse> GetAsync(string city, string? query, CancellationToken ct) =>
        Task.FromResult(new DiscoverResponse(false, city, [], null, query));
}
