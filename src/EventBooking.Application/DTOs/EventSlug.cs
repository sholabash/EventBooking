using System.Globalization;
using System.Text;

namespace EventBooking.Application.DTOs;

/// <summary>
/// Readable event URLs for people and search engines:
/// /events/{id}/afrobeats-night-live-lagos-2027-01-21. The ID still decides which event opens,
/// so old links without the words keep working and a title change never breaks a link.
/// </summary>
public static class EventSlug
{
    public static string For(string title, string city, DateTime startsAtUtc)
    {
        var text = $"{title} {city} {startsAtUtc:yyyy-MM-dd}".ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(text.Length);
        var dash = false;
        foreach (var c in text)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue; // é -> e
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') { sb.Append(c); dash = false; }
            else if (!dash && sb.Length > 0) { sb.Append('-'); dash = true; }
        }
        var slug = sb.ToString().Trim('-');
        return slug.Length > 90 ? slug[..90].Trim('-') : slug;
    }

    public static string Path(Guid id, string title, string city, DateTime startsAtUtc) =>
        $"events/{id}/{For(title, city, startsAtUtc)}";
}

/// <summary>SEO landing pages: one page per search people actually make, filled from live events.</summary>
public static class LandingPages
{
    public sealed record Topic(string Slug, string Title, string Description, string? Category, string? When);

    public static readonly IReadOnlyList<Topic> All =
    [
        new("this-weekend", "Things to do in Lagos this week", "Concerts, parties, comedy and tech events happening in Lagos in the next 7 days. All-in prices, split payment with friends.", null, "week"),
        new("concerts", "Concerts in Lagos", "Upcoming concerts and live music in Lagos. Buy tickets for your squad and everyone pays their own share.", "Music", null),
        new("parties", "Parties in Lagos", "The best upcoming parties in Lagos. Hold tickets for friends and split the payment.", "Party", null),
        new("tech-events", "Tech events in Lagos", "Tech meetups, conferences and hackathons in Lagos.", "Tech", null),
        new("comedy", "Comedy shows in Lagos", "Stand-up and comedy nights in Lagos.", "Comedy", null),
        new("food-and-drink", "Food and drink events in Lagos", "Food festivals, tastings and brunches in Lagos.", "FoodAndDrink", null),
        new("arts", "Art and culture events in Lagos", "Exhibitions, theatre, poetry and culture in Lagos.", "Arts", null),
        new("business", "Business events in Lagos", "Business conferences, summits and networking in Lagos.", "Business", null),
        new("wellness", "Wellness events in Lagos", "Fitness, yoga and wellness events in Lagos.", "Wellness", null)
    ];

    public static Topic? Find(string? slug) =>
        All.FirstOrDefault(t => string.Equals(t.Slug, slug, StringComparison.OrdinalIgnoreCase));
}
