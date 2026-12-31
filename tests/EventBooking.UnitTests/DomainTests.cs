using System.Security.Cryptography;
using System.Text;
using EventBooking.Domain.Common;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Waitlist;
using EventBooking.Infrastructure.Payments;

namespace EventBooking.UnitTests;

/// <summary>Business rules, tested without a database. Each test reads: arrange, act, assert.</summary>
public class DomainTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Start = Now.AddDays(30);

    private static Event NewEvent(SeatingMode mode = SeatingMode.Tiered) =>
        Event.Create(Guid.NewGuid(), "Lagos Tech Fest", "All things tech", "Landmark Centre", "Lagos",
            Start, Start.AddHours(6), mode, Now);

    private static Event PublishedTiered(out TicketTier regular, out TicketTier vip)
    {
        var ev = NewEvent();
        regular = ev.AddTier("Regular", 10_000m, 100);
        vip = ev.AddTier("VIP", 50_000m, 10);
        ev.Publish(Now);
        return ev;
    }

    // ---------------- Events ----------------

    [Fact]
    public void Event_InThePast_IsRejected() =>
        Assert.Throws<DomainException>(() => Event.Create(Guid.NewGuid(), "Old show", "", "Hall", "Lagos",
            Now.AddDays(-1), Now.AddDays(-1).AddHours(2), SeatingMode.Tiered, Now));

    [Fact]
    public void Event_EndingBeforeItStarts_IsRejected() =>
        Assert.Throws<DomainException>(() => Event.Create(Guid.NewGuid(), "Backwards", "", "Hall", "Lagos",
            Start, Start.AddHours(-1), SeatingMode.Tiered, Now));

    [Fact]
    public void Publish_WithoutTiers_IsRejected() =>
        Assert.Throws<DomainException>(() => NewEvent().Publish(Now));

    [Fact]
    public void LiveEvents_CanGetANewTier_ButNotLoseOne()
    {
        var ev = PublishedTiered(out var regular, out _);
        var late = ev.AddTier("Late entry", 15_000m, 50);
        Assert.Contains(late, ev.Tiers);
        Assert.Throws<DomainException>(() => ev.RemoveTier(regular.Id)); // people may have bought it
    }

    [Fact]
    public void Publishing_NamesTheTierThatHasNoSeats()
    {
        var ev = Event.Create(Guid.NewGuid(), "Gala", "", "Hall", "Lagos", Start, Start.AddHours(4), SeatingMode.Reserved, Now);
        ev.AddTier("REGULAR", 5_000m, 0);
        var error = Assert.Throws<DomainException>(() => ev.Publish(Now));
        Assert.Contains("REGULAR", error.Message);
    }

    [Fact]
    public void DraftSeatMapEvents_CanSwitchToTicketCounts()
    {
        var ev = Event.Create(Guid.NewGuid(), "Party", "", "Club", "Lagos", Start, Start.AddHours(4), SeatingMode.Reserved, Now);
        ev.SwitchToTicketCounts();
        Assert.Equal(SeatingMode.Tiered, ev.SeatingMode);
        Assert.Throws<DomainException>(() => ev.SwitchToTicketCounts()); // already counts
    }

    [Fact]
    public void Tiers_CanBeRenamed_ButNotToADuplicate()
    {
        var ev = PublishedTiered(out var regular, out _);
        ev.RenameTier(regular.Id, "Early bird");
        Assert.Equal("Early bird", regular.Name);
        Assert.Throws<DomainException>(() => ev.RenameTier(regular.Id, "vip"));
    }

    [Fact]
    public void CancelledEvents_CantBeChanged()
    {
        var ev = PublishedTiered(out var regular, out _);
        ev.Cancel();
        Assert.Throws<DomainException>(() => ev.AddTier("Late", 1m, 5));
        Assert.Throws<DomainException>(() => ev.RenameTier(regular.Id, "Other"));
    }

    [Fact]
    public void DuplicateTierNames_AreRejected()
    {
        var ev = NewEvent();
        ev.AddTier("VIP", 1m, 5);
        Assert.Throws<DomainException>(() => ev.AddTier("vip", 2m, 5));
    }

    [Fact]
    public void Event_IsOnSale_OnlyWhilePublishedAndUpcoming()
    {
        var ev = PublishedTiered(out _, out _);
        Assert.True(ev.IsOnSale(Now));
        Assert.False(ev.IsOnSale(Start.AddMinutes(1)));
        ev.Cancel();
        Assert.False(ev.IsOnSale(Now));
    }

    // ---------------- Seats ----------------

    [Fact]
    public void SeatSection_CreatesEverySeat_AndSetsTierCapacity()
    {
        var ev = NewEvent(SeatingMode.Reserved);
        var tier = ev.AddTier("Stalls", 15_000m, 0);

        var seats = Seat.CreateSection(ev, tier.Id, 'A', 'C', 10, new HashSet<string>());

        Assert.Equal(30, seats.Count);
        Assert.Equal(30, tier.Capacity);
        Assert.Contains(seats, s => s.Label == "C-10");
        Assert.All(seats, s => Assert.Equal(SeatStatus.Available, s.Status));
    }

    [Fact]
    public void SeatSection_RefusesDuplicateSeats()
    {
        var ev = NewEvent(SeatingMode.Reserved);
        var tier = ev.AddTier("Stalls", 15_000m, 0);
        Assert.Throws<DomainException>(() => Seat.CreateSection(ev, tier.Id, 'A', 'A', 5, new HashSet<string> { "A-3" }));
    }

    [Fact]
    public void Seats_CantBeAddedToATieredEvent()
    {
        var ev = NewEvent();
        var tier = ev.AddTier("Regular", 1m, 5);
        Assert.Throws<DomainException>(() => Seat.CreateSection(ev, tier.Id, 'A', 'B', 5, new HashSet<string>()));
    }

    // ---------------- Orders ----------------

    [Fact]
    public void Order_TotalsTheLines_WithPricesCopiedFromTiers()
    {
        var ev = PublishedTiered(out var regular, out var vip);

        var order = Order.ForTiers(ev, Guid.NewGuid(), new Dictionary<Guid, int> { [regular.Id] = 2, [vip.Id] = 1 },
            "key-1", Now.AddMinutes(10), Now);

        Assert.Equal(70_000m, order.Total);
        Assert.Equal(3, order.TicketCount);
        Assert.Equal(OrderStatus.Pending, order.Status);
    }

    [Fact]
    public void Order_MoreThanTenTickets_IsRejected()
    {
        var ev = PublishedTiered(out var regular, out _);
        Assert.Throws<DomainException>(() => Order.ForTiers(ev, Guid.NewGuid(),
            new Dictionary<Guid, int> { [regular.Id] = 11 }, "k", Now.AddMinutes(10), Now));
    }

    [Fact]
    public void Order_ForADraftEvent_IsRejected()
    {
        var ev = NewEvent();
        var tier = ev.AddTier("Regular", 1m, 5);
        Assert.Throws<DomainException>(() => Order.ForTiers(ev, Guid.NewGuid(),
            new Dictionary<Guid, int> { [tier.Id] = 1 }, "k", Now.AddMinutes(10), Now));
    }

    [Fact]
    public void Order_CanOnlyBePaidOnce()
    {
        var order = NewOrder();
        order.MarkPaid(Now);
        Assert.Throws<DomainException>(() => order.MarkPaid(Now));
    }

    [Fact]
    public void Order_ExpiresOnlyAfterTheHoldEnds()
    {
        var order = NewOrder();
        Assert.Throws<DomainException>(() => order.Expire(Now.AddMinutes(5)));

        order.Expire(Now.AddMinutes(10));
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.Throws<DomainException>(() => order.MarkPaid(Now.AddMinutes(11))); // too late
    }

    [Fact]
    public void Refund_ClosesTwentyFourHoursBeforeTheEvent_ExceptForTheOrganizer()
    {
        var order = NewOrder();
        order.MarkPaid(Now);
        var lastDay = Start.AddHours(-23);

        Assert.Throws<DomainException>(() => order.Refund(Start, lastDay, byOrganizer: false));
        order.Refund(Start, lastDay, byOrganizer: true);
        Assert.Equal(OrderStatus.Refunded, order.Status);
    }

    [Fact]
    public void UnpaidOrder_CantBeRefunded() =>
        Assert.Throws<DomainException>(() => NewOrder().Refund(Start, Now, byOrganizer: true));

    private static Order NewOrder()
    {
        var ev = PublishedTiered(out var regular, out _);
        return Order.ForTiers(ev, Guid.NewGuid(), new Dictionary<Guid, int> { [regular.Id] = 1 }, "k", Now.AddMinutes(10), Now);
    }

    // ---------------- Tickets ----------------

    [Fact]
    public void TicketCodes_AreReadable_AndUnique()
    {
        var codes = Enumerable.Range(0, 2000).Select(_ => Ticket.NewCode()).ToList();

        Assert.All(codes, c => Assert.Matches("^EVT-[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", c));
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Fact]
    public void Ticket_CanBeCheckedInOnlyOnce()
    {
        var ticket = Ticket.Issue(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "VIP", "C-7", Guid.NewGuid(), Now);

        ticket.CheckIn(Guid.NewGuid(), Now);
        var ex = Assert.Throws<DomainException>(() => ticket.CheckIn(Guid.NewGuid(), Now));
        Assert.Contains("Already checked in", ex.Message);
    }

    [Fact]
    public void VoidTicket_IsRefusedAtTheDoor()
    {
        var ticket = Ticket.Issue(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "VIP", null, Guid.NewGuid(), Now);
        ticket.MakeVoid();
        Assert.Throws<DomainException>(() => ticket.CheckIn(Guid.NewGuid(), Now));
    }

    // ---------------- Waitlist ----------------

    [Fact]
    public void Waitlist_Waiting_Offered_Converted()
    {
        var entry = WaitlistEntry.Join(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2, Now);

        entry.Offer(Guid.NewGuid(), Now.AddHours(1), Now);
        Assert.Equal(WaitlistStatus.Offered, entry.Status);

        entry.Convert();
        Assert.Equal(WaitlistStatus.Converted, entry.Status);
        Assert.Throws<DomainException>(entry.Leave);
    }

    [Fact]
    public void Waitlist_CantOfferTwice()
    {
        var entry = WaitlistEntry.Join(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, Now);
        entry.Offer(Guid.NewGuid(), Now.AddHours(1), Now);
        Assert.Throws<DomainException>(() => entry.Offer(Guid.NewGuid(), Now.AddHours(1), Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Waitlist_QuantityMustBeOneToFour(int quantity) =>
        Assert.Throws<DomainException>(() => WaitlistEntry.Join(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), quantity, Now));

    // ---------------- Money + Paystack ----------------

    [Theory]
    [InlineData("1500", 150000)]
    [InlineData("0.5", 50)]
    [InlineData("12345.67", 1234567)]
    public void Amounts_ConvertToKobo(string naira, long kobo) =>
        Assert.Equal(kobo, Money.ToMinorUnits(decimal.Parse(naira, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void PaystackSignature_AcceptsTheRealOne_AndRejectsATamperedBody()
    {
        const string secret = "sk_test_unit_test_secret";
        var body = Encoding.UTF8.GetBytes("{\"event\":\"charge.success\"}");
        var signature = Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), body));

        Assert.True(PaystackSignature.IsValid(secret, body, signature));
        Assert.False(PaystackSignature.IsValid(secret, Encoding.UTF8.GetBytes("{\"event\":\"charge.success\",\"x\":1}"), signature));
        Assert.False(PaystackSignature.IsValid(secret, body, null));
    }
}
