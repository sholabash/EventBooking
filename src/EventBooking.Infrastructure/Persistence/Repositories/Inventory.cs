using EventBooking.Application.Abstractions;
using EventBooking.Domain.Events;
using Microsoft.EntityFrameworkCore;

namespace EventBooking.Infrastructure.Persistence.Repositories;

/// <summary>
/// The anti-overselling core. Each method is ONE SQL UPDATE (EF Core ExecuteUpdate) whose WHERE
/// clause re-checks availability. PostgreSQL locks each row it updates; a second request that
/// wants the same row waits, then RE-CHECKS the WHERE against the new values. So if 500 people
/// try to buy the last ticket at once, exactly one UPDATE matches - the rest change 0 rows.
/// No "read, check in C#, then write" gap exists for a race to slip through.
/// </summary>
internal sealed class Inventory(AppDbContext db) : IInventory
{
    // UPDATE ticket_tiers SET "Held" = "Held" + @q WHERE "Id" = @id AND "Capacity" - "Sold" - "Held" >= @q
    public async Task<bool> TryHoldTierAsync(Guid tierId, int quantity, CancellationToken ct) =>
        await db.TicketTiers
            .Where(t => t.Id == tierId && t.Capacity - t.Sold - t.Held >= quantity)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Held, t => t.Held + quantity), ct) == 1;

    // UPDATE ticket_tiers SET "Capacity" = @c WHERE "Id" = @id AND "Sold" + "Held" <= @c
    public async Task<bool> TrySetTierCapacityAsync(Guid tierId, int capacity, CancellationToken ct) =>
        await db.TicketTiers
            .Where(t => t.Id == tierId && t.Sold + t.Held <= capacity)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Capacity, capacity), ct) == 1;

    // Price changes only before anyone has bought or is paying: everyone in a tier pays the same.
    public async Task<bool> TrySetTierPriceAsync(Guid tierId, decimal price, CancellationToken ct) =>
        await db.TicketTiers
            .Where(t => t.Id == tierId && t.Sold == 0 && t.Held == 0)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Price, price), ct) == 1;

    public Task ReleaseTierHoldAsync(Guid tierId, int quantity, CancellationToken ct) =>
        Expect(db.TicketTiers.Where(t => t.Id == tierId && t.Held >= quantity)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Held, t => t.Held - quantity), ct), "release hold");

    public Task ConfirmTierHoldAsync(Guid tierId, int quantity, CancellationToken ct) =>
        Expect(db.TicketTiers.Where(t => t.Id == tierId && t.Held >= quantity)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Held, t => t.Held - quantity)
                .SetProperty(t => t.Sold, t => t.Sold + quantity), ct), "confirm hold");

    public Task ReturnSoldTierAsync(Guid tierId, int quantity, CancellationToken ct) =>
        Expect(db.TicketTiers.Where(t => t.Id == tierId && t.Sold >= quantity)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Sold, t => t.Sold - quantity), ct), "return sold");

    public Task MoveSoldToHeldTierAsync(Guid tierId, int quantity, CancellationToken ct) =>
        Expect(db.TicketTiers.Where(t => t.Id == tierId && t.Sold >= quantity)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Sold, t => t.Sold - quantity)
                .SetProperty(t => t.Held, t => t.Held + quantity), ct), "move sold to held");

    // UPDATE seats SET "Status" = 'Held', "OrderId" = @o WHERE "Id" = ANY(@ids) AND "Status" = 'Available'
    public Task<int> HoldSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid orderId, CancellationToken ct) =>
        db.Seats.Where(s => seatIds.Contains(s.Id) && s.Status == SeatStatus.Available)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, SeatStatus.Held)
                .SetProperty(x => x.OrderId, orderId), ct);

    public Task<int> ReleaseSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid orderId, CancellationToken ct) =>
        db.Seats.Where(s => seatIds.Contains(s.Id) && s.OrderId == orderId && s.Status == SeatStatus.Held)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, SeatStatus.Available)
                .SetProperty(x => x.OrderId, (Guid?)null), ct);

    public Task<int> ConfirmSeatsAsync(Guid orderId, CancellationToken ct) =>
        db.Seats.Where(s => s.OrderId == orderId && s.Status == SeatStatus.Held)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SeatStatus.Sold), ct);

    public Task<int> ReturnSoldSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid orderId, CancellationToken ct) =>
        db.Seats.Where(s => seatIds.Contains(s.Id) && s.OrderId == orderId && s.Status == SeatStatus.Sold)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, SeatStatus.Available)
                .SetProperty(x => x.OrderId, (Guid?)null), ct);

    public Task<int> TransferSeatsAsync(IReadOnlyCollection<Guid> seatIds, Guid fromOrderId, Guid toOrderId, CancellationToken ct) =>
        db.Seats.Where(s => seatIds.Contains(s.Id) && s.OrderId == fromOrderId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, SeatStatus.Held)
                .SetProperty(x => x.OrderId, (Guid?)toOrderId), ct);

    /// <summary>These "give back" updates must always match exactly one row; if not, the counters are wrong - stop.</summary>
    private static async Task Expect(Task<int> update, string what)
    {
        if (await update != 1)
            throw new InvalidOperationException($"Inventory counters are inconsistent ({what}).");
    }
}
