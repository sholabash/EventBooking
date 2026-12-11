using EventBooking.Application.Abstractions;
using EventBooking.Application.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventBooking.Api.Controllers;

/// <summary>Real events happening in a city (from SerpApi / Google Events). Public, cached for hours.</summary>
[ApiController]
[Route("api/discover")]
[AllowAnonymous]
public sealed class DiscoverController(IExternalEventsProvider provider) : ControllerBase
{
    /// <summary>GET api/discover?city=Lagos&amp;q=concert</summary>
    [HttpGet]
    public async Task<ActionResult<DiscoverResponse>> Get(CancellationToken ct,
        [FromQuery] string city = "Lagos", [FromQuery] string? q = null)
    {
        city = string.IsNullOrWhiteSpace(city) ? "Lagos" : city.Trim();
        q = string.IsNullOrWhiteSpace(q) ? null : q.Trim();

        // This text goes into an outside API's search, so keep it short and plain.
        if (city.Length is < 2 or > 60 || !city.All(c => char.IsLetter(c) || c is ' ' or '-' or '.' or ','))
            return BadRequest(new { message = "City must be 2-60 letters." });
        if (q is not null && (q.Length > 50 || !q.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '&' or '\'')))
            return BadRequest(new { message = "Search words must be up to 50 letters or numbers." });

        return await provider.GetAsync(city, q, ct);
    }
}
