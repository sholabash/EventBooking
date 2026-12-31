namespace EventBooking.Web.Services;

/// <summary>The event categories (same names as the API's EventCategory) with a label and an emoji for the chips.</summary>
public static class Categories
{
    public sealed record Category(string Value, string Label, string Emoji);

    public static readonly IReadOnlyList<Category> All =
    [
        new("Music", "Music", "🎵"),
        new("Party", "Party", "🪩"),
        new("Tech", "Tech", "💻"),
        new("Business", "Business", "💼"),
        new("Comedy", "Comedy", "😂"),
        new("Arts", "Arts & culture", "🎨"),
        new("Sports", "Sports", "⚽"),
        new("FoodAndDrink", "Food & drink", "🍲"),
        new("Wellness", "Wellness", "🧘"),
        new("Community", "Community", "🤝"),
        new("Other", "Other", "✨")
    ];

    public static Category Of(string? value) =>
        All.FirstOrDefault(c => string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase)) ?? All[^1];

    /// <summary>Scarcity badge for an event card, or null when there's plenty left.</summary>
    public static string? Badge(EventBooking.Application.DTOs.EventSummaryResponse e)
    {
        if (e.SoldOut || e.Capacity == 0) return null;
        if (e.TicketsLeft <= 10) return $"🔥 Only {e.TicketsLeft} left";
        if (e.TicketsLeft * 100 <= e.Capacity * 25) return "⚡ Selling fast";
        return null;
    }
}
