using EventBooking.Domain.Common;
using EventBooking.Domain.Events;

namespace EventBooking.UnitTests;

/// <summary>Parties as well as concerts: tickets, passes or invites, and private events.</summary>
public class PartyEventTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private static Event NewParty() =>
        Event.Create(Guid.NewGuid(), "Tolu's 30th", "", "Lekki house", "Lagos", Now.AddDays(5), Now.AddDays(5).AddHours(6), SeatingMode.Tiered, Now);

    [Fact]
    public void Events_GiveTicketsByDefault()
    {
        var ev = NewParty();
        Assert.Equal(AdmissionType.Ticket, ev.AdmissionType);
        Assert.Equal("ticket", ev.AdmissionWord);
        Assert.False(ev.IsPrivate);
    }

    [Theory]
    [InlineData(AdmissionType.Pass, "pass")]
    [InlineData(AdmissionType.Invite, "invite")]
    public void HostsCanGivePassesOrInvites(AdmissionType type, string word)
    {
        var ev = NewParty();
        ev.SetAdmissionType(type);
        Assert.Equal(word, ev.AdmissionWord);
    }

    [Fact]
    public void UnknownAdmissionTypes_AreRejected() =>
        Assert.Throws<DomainException>(() => NewParty().SetAdmissionType((AdmissionType)99));

    [Fact]
    public void PrivateParties_CarryOverToTheNextEdition()
    {
        var ev = NewParty();
        ev.AddTier("Guest", 0m, 50);
        ev.SetAdmissionType(AdmissionType.Invite);
        ev.SetPrivate(true);
        ev.Publish(Now);

        var next = Event.NextEditionOf(ev, Now.AddDays(370), Now.AddDays(370).AddHours(6), Now);
        Assert.Equal(AdmissionType.Invite, next.AdmissionType);
        Assert.True(next.IsPrivate);
    }
}
