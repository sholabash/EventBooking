using EventBooking.Domain.Common;
using EventBooking.Domain.Tickets;

namespace EventBooking.UnitTests;

/// <summary>Send a ticket to a friend: one working copy at a time, and it can be passed on again.</summary>
public class TicketSharingTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Starts = Now.AddDays(3);
    private static readonly Guid Ada = Guid.NewGuid(), Tunde = Guid.NewGuid(), Funmi = Guid.NewGuid();

    private static Ticket AdasTicket() => Ticket.Issue(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Regular", null, Ada, Now);

    [Fact]
    public void HandOver_MovesTheTicket_AndChangesItsCode()
    {
        var ticket = AdasTicket();
        var oldCode = ticket.Code;
        var token = ticket.OpenShareLink(Ada, Starts, Now);

        Assert.Equal(Ticket.HashShareToken(token), ticket.ShareTokenHash);
        ticket.HandOver(Tunde, null, Starts, Now);

        Assert.Equal(Tunde, ticket.HolderUserId);
        Assert.Equal(Ada, ticket.ReceivedFromUserId);
        Assert.NotEqual(oldCode, ticket.Code); // Ada's screenshot no longer gets in
        Assert.Null(ticket.ShareTokenHash);    // the link works once
    }

    [Fact]
    public void AFriend_CanSendItOnAgain()
    {
        var ticket = AdasTicket();
        ticket.OpenShareLink(Ada, Starts, Now);
        ticket.HandOver(Tunde, null, Starts, Now);

        ticket.OpenShareLink(Tunde, Starts, Now);
        ticket.HandOver(Funmi, null, Starts, Now);

        Assert.Equal(Funmi, ticket.HolderUserId);
        Assert.Equal(Tunde, ticket.ReceivedFromUserId);
    }

    [Fact]
    public void OnlyTheHolder_CanSend_AndNotAfterTheEventStarts()
    {
        var ticket = AdasTicket();
        Assert.Throws<DomainException>(() => ticket.OpenShareLink(Tunde, Starts, Now));
        Assert.Throws<DomainException>(() => ticket.OpenShareLink(Ada, Now.AddMinutes(-1), Now));
    }

    [Fact]
    public void CancelledOrUsedLinks_CantBeClaimed()
    {
        var ticket = AdasTicket();
        ticket.OpenShareLink(Ada, Starts, Now);
        ticket.CloseShareLink();
        Assert.Throws<DomainException>(() => ticket.HandOver(Tunde, null, Starts, Now));
    }

    [Fact]
    public void ListingForResale_ClosesTheShareLink()
    {
        var ticket = AdasTicket();
        ticket.OpenShareLink(Ada, Starts, Now);
        ticket.ListForResale(Now);
        Assert.Null(ticket.ShareTokenHash);
        Assert.Throws<DomainException>(() => ticket.OpenShareLink(Ada, Starts, Now));
    }

    [Fact]
    public void YouCantClaimYourOwnTicket()
    {
        var ticket = AdasTicket();
        ticket.OpenShareLink(Ada, Starts, Now);
        Assert.Throws<DomainException>(() => ticket.HandOver(Ada, null, Starts, Now));
    }
}
