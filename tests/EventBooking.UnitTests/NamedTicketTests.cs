using EventBooking.Domain.Common;
using EventBooking.Domain.Events;
using EventBooking.Domain.Tickets;

namespace EventBooking.UnitTests;

/// <summary>Names on tickets, and "Named tickets only" events.</summary>
public class NamedTicketTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Starts = Now.AddDays(3);
    private static readonly Guid Ada = Guid.NewGuid(), Tunde = Guid.NewGuid();

    private static Ticket AdasTicket() => Ticket.Issue(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "VIP", null, Ada, Now);

    [Fact]
    public void Holder_CanNameATicket_AndSpacesAreTidied()
    {
        var t = AdasTicket();
        t.SetGuestName(Ada, "  Tunde   Bakare ", Starts, Starts, Now);
        Assert.Equal("Tunde Bakare", t.GuestName);
        t.SetGuestName(Ada, "", Starts, Starts, Now);
        Assert.Null(t.GuestName);
    }

    [Fact]
    public void OnlyTheHolder_CanNameIt_AndNotAfterTheEventStarts()
    {
        var t = AdasTicket();
        Assert.Throws<DomainException>(() => t.SetGuestName(Tunde, "Tunde", Starts, Starts, Now));
        Assert.Throws<DomainException>(() => t.SetGuestName(Ada, "Ada", Now, Now, Now));
    }

    [Fact]
    public void LockedNames_CantChange_ButAnEmptyTicketCanStillBeNamed()
    {
        var t = AdasTicket();
        var lockAt = Now.AddHours(-1); // inside the last 24 hours
        t.SetGuestName(Ada, "Ada Obi", lockAt, Starts, Now);          // was empty: allowed
        Assert.Throws<DomainException>(() => t.SetGuestName(Ada, "Someone Else", lockAt, Starts, Now));
        t.SetGuestName(Ada, "Ada Obi", lockAt, Starts, Now);          // same name: fine
    }

    [Fact]
    public void SendingToAFriend_PutsTheirNameOnIt()
    {
        var t = AdasTicket();
        t.SetGuestName(Ada, "Ada Obi", Starts, Starts, Now);
        t.OpenShareLink(Ada, Starts, Now);
        t.HandOver(Tunde, "Tunde Bakare", Starts, Now);
        Assert.Equal("Tunde Bakare", t.GuestName);
    }

    [Fact]
    public void NamedTicketEvents_LockNames24HoursBefore()
    {
        var ev = Event.Create(Guid.NewGuid(), "ID Party", "", "Club", "Lagos", Starts, Starts.AddHours(5), SeatingMode.Tiered, Now);
        Assert.Equal(Starts, ev.NamesLockAtUtc);
        ev.SetRequireNamedTickets(true);
        Assert.Equal(Starts.AddHours(-24), ev.NamesLockAtUtc);
    }
}
