using System.Security.Cryptography;
using EventBooking.Domain.Common;
using EventBooking.Domain.Events;
using EventBooking.Domain.Tickets;

namespace EventBooking.Domain.Orders;

/// <summary>
/// A purchase. State machine:
///   Pending --pay--> Paid --refund--> Refunded
///   Pending --time runs out--> Expired
///   Pending --buyer leaves--> Cancelled
/// Each method checks the current state, so for example an order can never be paid twice
/// or refunded before it was paid.
/// </summary>
public sealed class Order
{
    public const int MaxTicketsPerOrder = 10;
    public const int MaxReferenceLength = 100;

    private readonly List<OrderLine> _lines = [];

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public Guid UserId { get; private set; }
    public OrderStatus Status { get; private set; }
    public decimal Total { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the hold ends. A background job expires Pending orders after this time.</summary>
    public DateTime ExpiresAtUtc { get; private set; }

    /// <summary>The payment provider's reference (Paystack "reference"). Unique.</summary>
    public string? PaymentReference { get; private set; }
    public string? PaymentProvider { get; private set; }

    /// <summary>The checkout page URL. Re-used if the buyer clicks "Pay" again (providers reject a reused reference).</summary>
    public string? PaymentUrl { get; private set; }
    public DateTime? PaidAtUtc { get; private set; }
    public DateTime? RefundedAtUtc { get; private set; }

    /// <summary>Set when this order was created to offer a waitlist place.</summary>
    public Guid? WaitlistEntryId { get; private set; }

    /// <summary>Per-user key for "create order", so a double-click doesn't hold tickets twice.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    public uint Version { get; private set; }

    public IReadOnlyList<OrderLine> Lines => _lines;
    public int TicketCount => _lines.Sum(l => l.Quantity);
    public bool IsFree => Total == 0m;

    /// <summary>Squad tickets: the code every order of one squad shares (the link friends open).</summary>
    public string? SquadCode { get; private set; }

    /// <summary>A member's order points to the leader's order (the "pool") it was split from.</summary>
    public Guid? SquadPoolOrderId { get; private set; }

    /// <summary>True for the leader's order: it holds every share nobody has claimed yet.</summary>
    public bool IsSquadPool => SquadCode is not null && SquadPoolOrderId is null;

    /// <summary>Fair resale: set when this order buys a fan's listed ticket instead of new stock.</summary>
    public Guid? ResaleTicketId { get; private set; }
    public bool IsResale => ResaleTicketId is not null;

    /// <summary>Money already returned to this buyer because some of their tickets were resold.</summary>
    public decimal ResaleRefundedAmount { get; private set; }

    /// <summary>Free tickets the organizer gave away (e.g. to content creators). Never charged.</summary>
    public bool IsComplimentary { get; private set; }

    /// <summary>What a full refund would still return (the total minus resale payouts already made).</summary>
    public decimal RefundableAmount => Total - ResaleRefundedAmount;

    private Order() { } // for EF Core

    /// <summary>General admission: e.g. { VIP: 2, Regular: 1 }.</summary>
    public static Order ForTiers(Event ev, Guid userId, IReadOnlyDictionary<Guid, int> quantities,
        string idempotencyKey, DateTime expiresAtUtc, DateTime nowUtc)
    {
        if (ev.SeatingMode != SeatingMode.Tiered)
            throw new DomainException("This event has a seat map - choose seats instead.");
        if (quantities.Count == 0 || quantities.Values.Any(q => q < 1))
            throw new DomainException("Choose at least one ticket.");

        var order = NewOrder(ev, userId, idempotencyKey, expiresAtUtc, nowUtc);
        foreach (var (tierId, quantity) in quantities)
        {
            var tier = ev.FindTier(tierId);
            order._lines.Add(new OrderLine(order.Id, tier.Id, tier.Name, null, null, tier.Price, quantity));
        }

        order.FinishLines();
        return order;
    }

    /// <summary>Reserved seating: one line per chosen seat, priced by the seat's tier.</summary>
    public static Order ForSeats(Event ev, Guid userId, IReadOnlyList<Seat> seats,
        string idempotencyKey, DateTime expiresAtUtc, DateTime nowUtc)
    {
        if (ev.SeatingMode != SeatingMode.Reserved)
            throw new DomainException("This event has no seat map - choose ticket tiers instead.");
        if (seats.Count == 0)
            throw new DomainException("Choose at least one seat.");
        if (seats.Select(s => s.Id).Distinct().Count() != seats.Count)
            throw new DomainException("The same seat was chosen twice.");
        if (seats.Any(s => s.EventId != ev.Id))
            throw new DomainException("A chosen seat doesn't belong to this event.");

        var order = NewOrder(ev, userId, idempotencyKey, expiresAtUtc, nowUtc);
        foreach (var seat in seats.OrderBy(s => s.Row).ThenBy(s => s.Number))
        {
            var tier = ev.FindTier(seat.TierId);
            order._lines.Add(new OrderLine(order.Id, tier.Id, tier.Name, seat.Id, seat.Label, tier.Price, 1));
        }

        order.FinishLines();
        return order;
    }

    private static Order NewOrder(Event ev, Guid userId, string idempotencyKey, DateTime expiresAtUtc, DateTime nowUtc)
    {
        ev.EnsureOnSale(nowUtc);
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            throw new DomainException("A valid Idempotency-Key is required.");
        if (expiresAtUtc <= nowUtc)
            throw new DomainException("The hold must end in the future.");

        return new Order
        {
            Id = Guid.CreateVersion7(),
            EventId = ev.Id,
            UserId = userId,
            Status = OrderStatus.Pending,
            Currency = ev.Currency,
            CreatedAtUtc = nowUtc,
            ExpiresAtUtc = expiresAtUtc,
            IdempotencyKey = idempotencyKey
        };
    }

    private void FinishLines()
    {
        if (TicketCount > MaxTicketsPerOrder)
            throw new DomainException($"You can buy at most {MaxTicketsPerOrder} tickets per order.");
        Total = _lines.Sum(l => l.LineTotal);
    }

    // ------------------------------------------------------------------
    // Squad tickets: go together, pay separately
    // ------------------------------------------------------------------

    public const int SquadCodeLength = 8;
    public const int MinSquadSize = 2;

    /// <summary>
    /// The leader shares this checkout with friends. Every ticket stays held (nobody can take them),
    /// and the hold is extended so friends have time to pay their own share.
    /// </summary>
    public void StartSquad(string squadCode, DateTime squadExpiresAtUtc, DateTime nowUtc)
    {
        EnsureStatus(OrderStatus.Pending, "share");
        if (SquadCode is not null)
            throw new DomainException("This order is already shared with a squad.");
        if (WaitlistEntryId is not null || IsResale)
            throw new DomainException("Waitlist offers and resale tickets can't be split.");
        if (PaymentReference is not null)
            throw new DomainException("Payment was already started for this order.");
        if (TicketCount < MinSquadSize)
            throw new DomainException($"A squad needs at least {MinSquadSize} tickets.");
        if (IsFree)
            throw new DomainException("Free tickets don't need splitting.");
        if (IsPastHold(nowUtc))
            throw new DomainException("Your hold has ended. Please choose your tickets again.");
        if (string.IsNullOrWhiteSpace(squadCode) || squadCode.Length != SquadCodeLength)
            throw new DomainException("Invalid squad code.");

        SquadCode = squadCode;
        if (squadExpiresAtUtc > ExpiresAtUtc)
            ExpiresAtUtc = squadExpiresAtUtc;
    }

    /// <summary>
    /// A friend claims ONE share: one ticket moves out of the leader's order into a new Pending
    /// order in the friend's name, with the same hold end. The leader always keeps at least one.
    /// The caller moves the seat (if any) to the new order in the same transaction.
    /// </summary>
    public Order SplitShareFor(Event ev, Guid memberUserId, DateTime nowUtc)
    {
        if (!IsSquadPool)
            throw new DomainException("This order is not a squad.");
        EnsureStatus(OrderStatus.Pending, "join");
        if (ev.Id != EventId)
            throw new DomainException("Wrong event for this squad.");
        ev.EnsureOnSale(nowUtc);
        if (IsPastHold(nowUtc))
            throw new DomainException("This squad's hold has ended.");
        if (memberUserId == UserId)
            throw new DomainException("You're the squad leader - your ticket is already in your order.");
        if (PaymentReference is not null)
            throw new DomainException("The squad leader is already paying for the remaining tickets.");
        if (TicketCount < MinSquadSize)
            throw new DomainException("Every share in this squad has been claimed.");

        // The leader keeps the first seat / ticket; friends get them from the end.
        var line = _lines[^1];

        var member = new Order
        {
            Id = Guid.CreateVersion7(),
            EventId = EventId,
            UserId = memberUserId,
            Status = OrderStatus.Pending,
            Currency = Currency,
            CreatedAtUtc = nowUtc,
            ExpiresAtUtc = ExpiresAtUtc,
            IdempotencyKey = $"squad-{Id:N}", // also means: one share per person per squad
            SquadCode = SquadCode,
            SquadPoolOrderId = Id
        };
        member._lines.Add(new OrderLine(member.Id, line.TierId, line.TierName, line.SeatId, line.SeatLabel, line.UnitPrice, 1));
        member.FinishLines();

        if (line.Quantity > 1) line.RemoveOne();
        else _lines.Remove(line);
        FinishLines();

        return member;
    }

    /// <summary>8 random characters, easy to read out loud (no I, L, O, U).</summary>
    public static string NewSquadCode()
    {
        const string alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        Span<byte> bytes = stackalloc byte[SquadCodeLength];
        RandomNumberGenerator.Fill(bytes);
        var chars = new char[SquadCodeLength];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[bytes[i] & 31];
        return new string(chars);
    }

    // ------------------------------------------------------------------
    // Fair resale: face value only, matched through the waitlist first
    // ------------------------------------------------------------------

    /// <summary>
    /// Buys one listed ticket at the price the seller paid (never more). No new stock is used:
    /// on payment the seller's ticket is voided and a fresh one (new code) is issued to the buyer.
    /// </summary>
    public static Order ForResale(Event ev, Guid buyerUserId, Ticket listed, decimal faceValue,
        string idempotencyKey, DateTime expiresAtUtc, DateTime nowUtc)
    {
        if (listed.EventId != ev.Id)
            throw new DomainException("That ticket belongs to another event.");
        if (listed.Status != TicketStatus.Listed)
            throw new DomainException("That ticket is no longer for resale.");
        if (listed.HolderUserId == buyerUserId)
            throw new DomainException("You can't buy your own ticket.");
        Money.EnsureValidPrice(faceValue);

        var order = NewOrder(ev, buyerUserId, idempotencyKey, expiresAtUtc, nowUtc);
        order.ResaleTicketId = listed.Id;
        order._lines.Add(new OrderLine(order.Id, listed.TierId, listed.TierName, null, listed.SeatLabel, faceValue, 1));
        order.FinishLines();
        return order;
    }

    public const int MaxComplimentaryTickets = 10;

    /// <summary>
    /// Organizer gives free tickets (creators, press, partners). Tiered events only.
    /// The caller holds and confirms the stock, then marks it paid, in one transaction.
    /// </summary>
    public static Order Complimentary(Event ev, Guid userId, TicketTier tier, int quantity, string idempotencyKey, DateTime nowUtc)
    {
        if (ev.SeatingMode != SeatingMode.Tiered)
            throw new DomainException("Complimentary tickets are for events without a seat map.");
        if (quantity is < 1 or > MaxComplimentaryTickets)
            throw new DomainException($"Give 1-{MaxComplimentaryTickets} complimentary tickets at a time.");
        if (tier.EventId != ev.Id)
            throw new DomainException("That tier belongs to another event.");

        var order = NewOrder(ev, userId, idempotencyKey, nowUtc.AddMinutes(1), nowUtc);
        order.IsComplimentary = true;
        order._lines.Add(new OrderLine(order.Id, tier.Id, tier.Name, null, null, 0m, quantity));
        order.FinishLines();
        return order;
    }

    /// <summary>Records money returned to this (seller's) order because one of its tickets was resold.</summary>
    public void RecordResaleRefund(decimal amount)
    {
        EnsureStatus(OrderStatus.Paid, "pay out a resale for");
        if (amount < 0 || ResaleRefundedAmount + amount > Total)
            throw new DomainException("Resale payout can't exceed what was paid.");
        ResaleRefundedAmount += amount;
    }

    /// <summary>Marks this order as the offer made to someone on the waitlist.</summary>
    public void LinkToWaitlist(Guid waitlistEntryId) => WaitlistEntryId = waitlistEntryId;

    /// <summary>The reference we give the payment provider. Derived from the order ID, so it's unique.</summary>
    public string NewPaymentReference() => $"EVB-{Id:N}";

    public void AttachPayment(string provider, string reference, string paymentUrl)
    {
        EnsureStatus(OrderStatus.Pending, "start payment for");
        if (PaymentReference is not null)
            throw new DomainException("Payment was already started for this order.");
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > MaxReferenceLength)
            throw new DomainException("Invalid payment reference.");

        PaymentProvider = provider;
        PaymentReference = reference;
        PaymentUrl = paymentUrl;
    }

    /// <summary>
    /// Payment confirmed. Allowed even a little after ExpiresAtUtc as long as the order is still
    /// Pending: until the expiry job runs, the tickets are still held for this buyer.
    /// </summary>
    public void MarkPaid(DateTime nowUtc)
    {
        EnsureStatus(OrderStatus.Pending, "pay");
        Status = OrderStatus.Paid;
        PaidAtUtc = nowUtc;
    }

    public bool IsPastHold(DateTime nowUtc) => Status == OrderStatus.Pending && nowUtc >= ExpiresAtUtc;

    public void Expire(DateTime nowUtc)
    {
        if (!IsPastHold(nowUtc))
            throw new DomainException("Only a pending order whose hold has ended can expire.");
        Status = OrderStatus.Expired;
    }

    public void Cancel()
    {
        EnsureStatus(OrderStatus.Pending, "cancel");
        Status = OrderStatus.Cancelled;
    }

    /// <summary>
    /// Attendees may refund until 24 hours before the start. Organizers cancelling the event
    /// refund everyone regardless (<paramref name="byOrganizer"/>).
    /// </summary>
    public void Refund(DateTime eventStartsAtUtc, DateTime nowUtc, bool byOrganizer)
    {
        EnsureCanRefund(eventStartsAtUtc, nowUtc, byOrganizer);
        Status = OrderStatus.Refunded;
        RefundedAtUtc = nowUtc;
    }

    /// <summary>Checks the refund rules WITHOUT changing anything (we check before calling the bank).</summary>
    public void EnsureCanRefund(DateTime eventStartsAtUtc, DateTime nowUtc, bool byOrganizer)
    {
        EnsureStatus(OrderStatus.Paid, "refund");
        if (byOrganizer)
            return;
        if (eventStartsAtUtc - nowUtc < RefundCutoff)
            throw new DomainException("Refunds close 24 hours before the event starts.");
        if (IsResale)
            throw new DomainException("Resale tickets can't be refunded - but you can resell them at face value.");
        if (ResaleRefundedAmount > 0)
            throw new DomainException("Some tickets from this order were resold, so it can't be refunded. Resell the others instead.");
    }

    public bool CanBeRefundedByAttendee(DateTime eventStartsAtUtc, DateTime nowUtc) =>
        Status == OrderStatus.Paid && eventStartsAtUtc - nowUtc >= RefundCutoff && !IsResale && ResaleRefundedAmount == 0;

    public static readonly TimeSpan RefundCutoff = TimeSpan.FromHours(24);

    /// <summary>Set when a payment arrived AFTER this order expired and we refunded it automatically.</summary>
    public DateTime? LatePaymentRefundedAtUtc { get; private set; }

    public void MarkLatePaymentRefunded(DateTime nowUtc)
    {
        if (Status is not (OrderStatus.Expired or OrderStatus.Cancelled))
            throw new DomainException("Only an expired or cancelled order can have a late payment refunded.");
        LatePaymentRefundedAtUtc ??= nowUtc;
    }

    private void EnsureStatus(OrderStatus expected, string action)
    {
        if (Status != expected)
            throw new DomainException($"Can't {action} an order that is {Status.ToString().ToLowerInvariant()}.");
    }
}
