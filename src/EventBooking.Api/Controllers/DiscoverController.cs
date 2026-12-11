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
    /// <summary>GET api/discover?city=Lagos</summary>
    [HttpGet]
    public async Task<ActionResult<DiscoverResponse>> Get(CancellationToken ct, [FromQuery] string city = "Lagos")
    {
        city = city.Trim();
        // Letters, spaces, dots and dashes only - this text goes into an outside API's query.
        if (city.Length is < 2 or > 60 || !city.All(c => char.IsLetter(c) || c is ' ' or '-' or '.' or ','))
            return BadRequest(new { message = "City must be 2-60 letters." });

        return await provider.GetAsync(city, ct);
    }
}
