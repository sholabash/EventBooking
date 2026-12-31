using EventBooking.Domain.Common;
using EventBooking.Domain.Events;

namespace EventBooking.UnitTests;

/// <summary>Door-team links: secret, per event, switch-off-able, and they stop after the event.</summary>
public class ScannerLinkTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private static Event NewEvent()
    {
        var ev = Event.Create(Guid.NewGuid(), "Door Test Party", "", "Club", "Lagos", Now.AddDays(2), Now.AddDays(2).AddHours(6), SeatingMode.Tiered, Now);
        ev.AddTier("Regular", 5_000m, 100);
        ev.Publish(Now);
        return ev;
    }

    [Fact]
    public void Link_StoresOnlyAHashOfTheSecret()
    {
        var ev = NewEvent();
        var (link, token) = ScannerLink.Create(ev, "Gate 1 - Tunde", Now);
        Assert.Equal(ScannerLink.TokenLength, token.Length);
        Assert.NotEqual(token, link.TokenHash);
        Assert.Equal(ScannerLink.Hash(token), link.TokenHash);
        Assert.Equal(ScannerLink.Hash(token.ToUpperInvariant()), link.TokenHash); // case doesn't matter when typed
    }

    [Fact]
    public void Links_AreDifferentEveryTime()
    {
        var ev = NewEvent();
        Assert.NotEqual(ScannerLink.Create(ev, "A", Now).Token, ScannerLink.Create(ev, "B", Now).Token);
    }

    [Fact]
    public void Link_Works_UntilSwitchedOff()
    {
        var ev = NewEvent();
        var (link, _) = ScannerLink.Create(ev, "Gate 1", Now);
        Assert.True(link.WorksFor(ev, Now));
        link.Revoke(Now);
        Assert.False(link.WorksFor(ev, Now));
    }

    [Fact]
    public void Link_StopsWorking_12HoursAfterTheEvent_AndOnlyForItsOwnEvent()
    {
        var ev = NewEvent();
        var (link, _) = ScannerLink.Create(ev, "Gate 1", Now);
        Assert.True(link.WorksFor(ev, ev.EndsAtUtc.AddHours(11)));
        Assert.False(link.WorksFor(ev, ev.EndsAtUtc.AddHours(12)));
        Assert.False(link.WorksFor(NewEvent(), Now));
    }

    [Fact]
    public void Link_NeedsAName() =>
        Assert.Throws<DomainException>(() => ScannerLink.Create(NewEvent(), "  ", Now));
}
