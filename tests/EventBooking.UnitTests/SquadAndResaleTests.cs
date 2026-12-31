using EventBooking.Domain.Common;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;

namespace EventBooking.UnitTests;

/// <summary>Squad tickets ("go together, pay separately"), fair resale and categories.</summary>
public class SquadAndResaleTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Start = Now.AddDays(30);

    private static Event Published(out TicketTier regular)
    {
        var ev = Event.Create(Guid.NewGuid(), "Afrobeats Night", "Live band", "Eko Hotel", "Lagos",
            Start, Start.AddHours(5), SeatingMode.Tiered, Now);
        regular = ev.AddTier("Regular", 15_000m, 100);
        ev.Publish(Now);
        return ev;
    }

    private static Order Hold(Event ev, TicketTier tier, int quantity, Guid? userId = null) =>
        Order.ForTiers(ev, userId ?? Guid.NewGuid(), new Dictionary<Guid, int> { [tier.Id] = quantity },
            Guid.NewGuid().ToString(), Now.AddMinutes(10), Now);

    // ---------------- Squad tickets ----------------

    [Fact]
    public void StartSquad_ExtendsTheHold_AndSetsTheCode()
    {
        var ev = Published(out var regular);
        var order = Hold(ev, regular, 4);

        order.StartSquad(Order.NewSquadCode(), Now.AddMinutes(60), Now);

        Assert.True(order.IsSquadPool);
        Assert.Equal(Order.SquadCodeLength, order.SquadCode!.Length);
        Assert.Equal(Now.AddMinutes(60), order.ExpiresAtUtc);
    }

    [Fact]
    public void StartSquad_NeedsAtLeastTwoTickets()
    {
        var ev = Published(out var regular);
        var order = Hold(ev, regular, 1);
        Assert.Throws<DomainException>(() => order.StartSquad(Order.NewSquadCode(), Now.AddMinutes(60), Now));
    }

    [Fact]
    public void SplitShare_MovesOneTicket_AndKeepsTotalsRight()
    {
        var ev = Published(out var regular);
        var pool = Hold(ev, regular, 3);
        pool.StartSquad(Order.NewSquadCode(), Now.AddMinutes(60), Now);
        var friend = Guid.NewGuid();

        var share = pool.SplitShareFor(ev, friend, Now);

        Assert.Equal(2, pool.TicketCount);
        Assert.Equal(30_000m, pool.Total);
        Assert.Equal(1, share.TicketCount);
        Assert.Equal(15_000m, share.Total);
        Assert.Equal(friend, share.UserId);
        Assert.Equal(pool.Id, share.SquadPoolOrderId);
        Assert.Equal(pool.SquadCode, share.SquadCode);
        Assert.Equal(pool.ExpiresAtUtc, share.ExpiresAtUtc);
        Assert.Equal(OrderStatus.Pending, share.Status);
        Assert.False(share.IsSquadPool);
    }

    [Fact]
    public void SplitShare_AlwaysLeavesTheLeaderOneTicket()
    {
        var ev = Published(out var regular);
        var pool = Hold(ev, regular, 2);
        pool.StartSquad(Order.NewSquadCode(), Now.AddMinutes(60), Now);

        pool.SplitShareFor(ev, Guid.NewGuid(), Now);

        Assert.Equal(1, pool.TicketCount);
        Assert.Throws<DomainException>(() => pool.SplitShareFor(ev, Guid.NewGuid(), Now));
    }

    [Fact]
    public void SplitShare_LeaderCantClaimTheirOwnSquad()
    {
        var ev = Published(out var regular);
        var leader = Guid.NewGuid();
        var pool = Hold(ev, regular, 3, leader);
        pool.StartSquad(Order.NewSquadCode(), Now.AddMinutes(60), Now);
        Assert.Throws<DomainException>(() => pool.SplitShareFor(ev, leader, Now));
    }

    [Fact]
    public void SplitShare_IsClosed_OnceTheLeaderStartsPaying()
    {
        var ev = Published(out var regular);
        var pool = Hold(ev, regular, 3);
        pool.StartSquad(Order.NewSquadCode(), Now.AddMinutes(60), Now);
        pool.AttachPayment("Simulated", pool.NewPaymentReference(), "https://pay.example/x");

        Assert.Throws<DomainException>(() => pool.SplitShareFor(ev, Guid.NewGuid(), Now));
    }

    [Fact]
    public void SplitShare_IsClosed_AfterTheHoldEnds()
    {
        var ev = Published(out var regular);
        var pool = Hold(ev, regular, 3);
        pool.StartSquad(Order.NewSquadCode(), Now.AddMinutes(60), Now);
        Assert.Throws<DomainException>(() => pool.SplitShareFor(ev, Guid.NewGuid(), Now.AddMinutes(61)));
    }

    [Fact]
    public void SquadCodes_AreRandom_AndReadable()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => Order.NewSquadCode()).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c => Assert.DoesNotContain(c, ch => "ILOU".Contains(ch)));
    }

    // ---------------- Fair resale ----------------

    private static Ticket IssuedTo(Guid holder, Event ev, TicketTier tier) =>
        Ticket.Issue(Guid.NewGuid(), ev.Id, tier.Id, tier.Name, null, holder, Now);

    [Fact]
    public void ListedTicket_CantBeUsedAtTheDoor()
    {
        var ev = Published(out var regular);
        var ticket = IssuedTo(Guid.NewGuid(), ev, regular);
        ticket.ListForResale(Now);

        Assert.Equal(TicketStatus.Listed, ticket.Status);
        Assert.Throws<DomainException>(() => ticket.CheckIn(Guid.NewGuid(), Now));
    }

    [Fact]
    public void Resale_IsAtFaceValue_AndGivesTheBuyerAPendingOrder()
    {
        var ev = Published(out var regular);
        var ticket = IssuedTo(Guid.NewGuid(), ev, regular);
        ticket.ListForResale(Now);
        var buyer = Guid.NewGuid();

        var order = Order.ForResale(ev, buyer, ticket, 15_000m, "k1", Now.AddMinutes(10), Now);
        ticket.ReserveForResale(order.Id);

        Assert.True(order.IsResale);
        Assert.Equal(15_000m, order.Total);
        Assert.Equal(1, order.TicketCount);
        Assert.False(ticket.IsAvailableForResale);
    }

    [Fact]
    public void Resale_SellerCantBuyTheirOwnTicket()
    {
        var ev = Published(out var regular);
        var seller = Guid.NewGuid();
        var ticket = IssuedTo(seller, ev, regular);
        ticket.ListForResale(Now);
        Assert.Throws<DomainException>(() => Order.ForResale(ev, seller, ticket, 15_000m, "k1", Now.AddMinutes(10), Now));
    }

    [Fact]
    public void Resale_ListingCantBeReservedTwice()
    {
        var ev = Published(out var regular);
        var ticket = IssuedTo(Guid.NewGuid(), ev, regular);
        ticket.ListForResale(Now);
        ticket.ReserveForResale(Guid.NewGuid());
        Assert.Throws<DomainException>(() => ticket.ReserveForResale(Guid.NewGuid()));
    }

    [Fact]
    public void Resale_UnpaidReservation_OpensTheListingAgain()
    {
        var ev = Published(out var regular);
        var ticket = IssuedTo(Guid.NewGuid(), ev, regular);
        ticket.ListForResale(Now);
        var orderId = Guid.NewGuid();
        ticket.ReserveForResale(orderId);

        ticket.ReleaseResaleReservation(orderId);

        Assert.True(ticket.IsAvailableForResale);
    }

    [Fact]
    public void Resale_CantUnlist_WhileSomeoneIsPaying()
    {
        var ev = Published(out var regular);
        var ticket = IssuedTo(Guid.NewGuid(), ev, regular);
        ticket.ListForResale(Now);
        ticket.ReserveForResale(Guid.NewGuid());
        Assert.Throws<DomainException>(() => ticket.Unlist());
    }

    [Fact]
    public void Resold_VoidsTheSellersTicket_AndPayoutRunsOnce()
    {
        var ev = Published(out var regular);
        var ticket = IssuedTo(Guid.NewGuid(), ev, regular);
        ticket.ListForResale(Now);
        var orderId = Guid.NewGuid();
        ticket.ReserveForResale(orderId);

        ticket.MarkResold(orderId, Now);
        ticket.StartSellerPayout(Now);

        Assert.Equal(TicketStatus.Void, ticket.Status);
        Assert.Throws<DomainException>(() => ticket.StartSellerPayout(Now)); // a second run can't pay again
        ticket.FinishSellerPayout(succeeded: true, Now);
        Assert.NotNull(ticket.SellerPaidOutAtUtc);
    }

    [Fact]
    public void FailedPayout_CanBeRetried()
    {
        var ev = Published(out var regular);
        var ticket = IssuedTo(Guid.NewGuid(), ev, regular);
        ticket.ListForResale(Now);
        var orderId = Guid.NewGuid();
        ticket.ReserveForResale(orderId);
        ticket.MarkResold(orderId, Now);

        ticket.StartSellerPayout(Now);
        ticket.FinishSellerPayout(succeeded: false, Now);
        ticket.StartSellerPayout(Now); // allowed again

        Assert.Null(ticket.SellerPaidOutAtUtc);
    }

    [Fact]
    public void ResaleBuyer_CantRefund_ButSellerFullRefundIsReduced()
    {
        var ev = Published(out var regular);
        var sellerOrder = Hold(ev, regular, 2);
        sellerOrder.MarkPaid(Now);

        sellerOrder.RecordResaleRefund(15_000m);

        Assert.Equal(15_000m, sellerOrder.RefundableAmount);
        Assert.False(sellerOrder.CanBeRefundedByAttendee(Start, Now)); // resell the other one instead
        Assert.Throws<DomainException>(() => sellerOrder.RecordResaleRefund(20_000m)); // never more than paid
    }

    // ---------------- Categories ----------------

    [Fact]
    public void Event_DefaultsToOther_AndCanBeCategorised()
    {
        var ev = Published(out _);
        Assert.Equal(EventCategory.Other, ev.Category);
        ev.SetCategory(EventCategory.Music);
        Assert.Equal(EventCategory.Music, ev.Category);
        Assert.Throws<DomainException>(() => ev.SetCategory((EventCategory)999));
    }
}
