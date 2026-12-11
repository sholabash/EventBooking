using EventBooking.Application.DTOs;

namespace EventBooking.Application.Abstractions;

/// <summary>
/// Real events happening in a city, from an outside source. These are NOT bookable here;
/// the website shows them as "happening around town" with a link to where tickets are sold.
/// Implementation: SerpApi's Google Events engine (Infrastructure).
/// </summary>
public interface IExternalEventsProvider
{
    Task<DiscoverResponse> GetAsync(string city, CancellationToken ct);
}
