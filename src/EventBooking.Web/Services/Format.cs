using System.Globalization;

namespace EventBooking.Web.Services;

/// <summary>Display helpers: money with the right symbol, dates in the visitor's time zone.</summary>
public static class Format
{
    public static string Money(decimal amount, string currency = "NGN")
    {
        var symbol = currency switch { "NGN" => "₦", "USD" => "$", "EUR" => "€", "GBP" => "£", _ => currency + " " };
        var digits = amount == decimal.Truncate(amount) ? "N0" : "N2"; // ₦15,000 rather than ₦15,000.00
        return symbol + amount.ToString(digits, CultureInfo.InvariantCulture);
    }

    public static string Price(decimal amount, string currency = "NGN") => amount == 0 ? "Free" : Money(amount, currency);

    public static string When(DateTime utc) => utc.ToLocalTime().ToString("ddd d MMM yyyy · h:mm tt", CultureInfo.InvariantCulture);

    public static string Day(DateTime utc) => utc.ToLocalTime().ToString("dd", CultureInfo.InvariantCulture);

    public static string Month(DateTime utc) => utc.ToLocalTime().ToString("MMM", CultureInfo.InvariantCulture).ToUpperInvariant();
}
