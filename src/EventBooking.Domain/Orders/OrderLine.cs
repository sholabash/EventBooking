namespace EventBooking.Domain.Orders;

/// <summary>
/// One line of an order. Tiered: "VIP x 2". Reserved: one line per seat, "Regular, seat C-7".
/// The price is COPIED from the tier when ordering, so a later price change doesn't affect it.
/// </summary>
public sealed class OrderLine
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid TierId { get; private set; }
    public string TierName { get; private set; } = string.Empty;
    public Guid? SeatId { get; private set; }
    public string? SeatLabel { get; private set; }
    public decimal UnitPrice { get; private set; }
    public int Quantity { get; private set; }

    public decimal LineTotal => UnitPrice * Quantity;

    private OrderLine() { } // for EF Core

    /// <summary>One ticket of this line goes to a squad member's order.</summary>
    internal void RemoveOne()
    {
        if (Quantity <= 1)
            throw new InvalidOperationException("Remove the whole line instead.");
        Quantity--;
    }

    internal OrderLine(Guid orderId, Guid tierId, string tierName, Guid? seatId, string? seatLabel, decimal unitPrice, int quantity)
    {
        Id = Guid.CreateVersion7();
        OrderId = orderId;
        TierId = tierId;
        TierName = tierName;
        SeatId = seatId;
        SeatLabel = seatLabel;
        UnitPrice = unitPrice;
        Quantity = quantity;
    }
}
