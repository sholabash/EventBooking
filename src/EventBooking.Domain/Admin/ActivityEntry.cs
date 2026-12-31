namespace EventBooking.Domain.Admin;

/// <summary>Which part of the platform a change was in (the admin feed's filters).</summary>
public enum ActivityArea
{
    Account = 1,
    Event = 2,
    Money = 3,
    Ticket = 4,
    Door = 5,
    Moderation = 6
}

/// <summary>
/// One line in the admins' activity feed: who changed what, when, on which event.
/// Written automatically when changes are saved, so new features are covered too.
/// </summary>
public sealed class ActivityEntry
{
    public const int MaxSummaryLength = 300;

    public Guid Id { get; private set; }
    public DateTime AtUtc { get; private set; }
    public ActivityArea Area { get; private set; }
    /// <summary>Short machine name, e.g. "event.published".</summary>
    public string Action { get; private set; } = string.Empty;
    /// <summary>Plain-language line, e.g. "Date/place changed: Sat 3 Jan → Sat 10 Jan".</summary>
    public string Summary { get; private set; } = string.Empty;
    public Guid? ActorUserId { get; private set; }
    public Guid? EventId { get; private set; }
    /// <summary>Money or safety: refunds, cancellations, date moves, admin access, suspensions.</summary>
    public bool Important { get; private set; }

    private ActivityEntry() { } // for EF Core

    public static ActivityEntry Create(ActivityArea area, string action, string summary, Guid? actorUserId, Guid? eventId,
        bool important, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        AtUtc = nowUtc,
        Area = area,
        Action = action.Length > 40 ? action[..40] : action,
        Summary = summary.Length > MaxSummaryLength ? summary[..(MaxSummaryLength - 1)] + "…" : summary,
        ActorUserId = actorUserId,
        EventId = eventId,
        Important = important
    };
}
