using EventBooking.Application.DTOs;

namespace EventBooking.Application.Abstractions;

/// <summary>
/// Real events happening in a city, from an outside source. These are NOT bookable here;
/// the website shows them as "happening around town" with a link to where tickets are sold.
/// Implementation: SerpApi's Google Events engine (Infrastructure).
/// </summary>
public interface IExternalEventsProvider
{
    /// <param name="city">e.g. "Lagos".</param>
    /// <param name="query">Optional words, e.g. "concert" -> Google search "concert events in Lagos".</param>
    Task<DiscoverResponse> GetAsync(string city, string? query, CancellationToken ct);
}
