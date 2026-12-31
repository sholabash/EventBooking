using EventBooking.Domain.Admin;

namespace EventBooking.UnitTests;

public class ActivityEntryTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void LongSummaries_AreShortened_NotRejected()
    {
        var e = ActivityEntry.Create(ActivityArea.Event, "event.edited", new string('x', 500), null, null, false, Now);
        Assert.Equal(ActivityEntry.MaxSummaryLength, e.Summary.Length);
        Assert.EndsWith("…", e.Summary);
    }

    [Fact]
    public void Entries_KeepWhoWhatWhen()
    {
        var actor = Guid.NewGuid();
        var ev = Guid.NewGuid();
        var e = ActivityEntry.Create(ActivityArea.Money, "order.refunded", "Refund: ₦10,000", actor, ev, true, Now);
        Assert.Equal((ActivityArea.Money, actor, ev, true, Now), (e.Area, e.ActorUserId, e.EventId, e.Important, e.AtUtc));
    }
}
