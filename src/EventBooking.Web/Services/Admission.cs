namespace EventBooking.Web.Services;

/// <summary>An event gives tickets, passes or invites; this picks the right word for the screen.</summary>
public static class Admission
{
    public static readonly (string Value, string Label, string Hint)[] Options =
    [
        ("Ticket", "🎟️ Tickets", "Concerts, shows, festivals"),
        ("Pass", "🎫 Passes", "Parties, club nights, meet-ups"),
        ("Invite", "💌 Invites", "Birthdays, weddings, private parties")
    ];

    /// <summary>"ticket" / "pass" / "invite"; plural "tickets" / "passes" / "invites".</summary>
    public static string Word(string? type, bool plural = false) => (type, plural) switch
    {
        ("Pass", false) => "pass",
        ("Pass", true) => "passes",
        ("Invite", false) => "invite",
        ("Invite", true) => "invites",
        (_, false) => "ticket",
        _ => "tickets"
    };

    public static string Title(string? type, bool plural = false)
    {
        var w = Word(type, plural);
        return char.ToUpperInvariant(w[0]) + w[1..];
    }
}
