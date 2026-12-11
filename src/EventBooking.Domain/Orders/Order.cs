using EventBooking.Domain.Common;
using EventBooking.Domain.Events;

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
        if (!byOrganizer && eventStartsAtUtc - nowUtc < RefundCutoff)
            throw new DomainException("Refunds close 24 hours before the event starts.");
    }

    public bool CanBeRefundedByAttendee(DateTime eventStartsAtUtc, DateTime nowUtc) =>
        Status == OrderStatus.Paid && eventStartsAtUtc - nowUtc >= RefundCutoff;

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
