namespace EventBooking.Domain.Events;

/// <summary>
/// A price level: "Regular ₦10,000", "VIP ₦50,000". In a Reserved event, every seat belongs to a tier.
///
/// Sold and Held are inventory COUNTERS. They are never changed by loading the tier, editing it
/// in C# and saving (two buyers would both read "1 left" and both succeed). Instead the database
/// changes them with one atomic statement, e.g.
///   UPDATE ticket_tiers SET "Held" = "Held" + 2 WHERE "Id" = @id AND "Capacity" - "Sold" - "Held" >= 2
/// If 0 rows changed, there weren't enough tickets. See IInventory.
/// </summary>
public sealed class TicketTier
{
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public decimal Price { get; private set; }
    public int Capacity { get; private set; }
    public int Sold { get; private set; }
    public int Held { get; private set; }
    public int SortOrder { get; private set; }

    public int Available => Capacity - Sold - Held;

    private TicketTier() { } // for EF Core

    internal TicketTier(Guid eventId, string name, decimal price, int capacity, int sortOrder)
    {
        Id = Guid.CreateVersion7();
        EventId = eventId;
        Name = name;
        Price = price;
        Capacity = capacity;
        SortOrder = sortOrder;
    }

    /// <summary>Reserved events: each seat added to this tier adds one to its capacity (draft only).</summary>
    internal void AddSeatCapacity(int seats) => Capacity += seats;

    internal void Rename(string name) => Name = name;
}
