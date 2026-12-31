using EventBooking.Application.Abstractions;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;

namespace EventBooking.Application.Services;

/// <summary>
/// Decides what happens to tickets that come BACK (an order expired, was cancelled or refunded):
///   1. People on the waitlist for that tier get them first, as a time-limited OFFER
///      (a Pending order in their name, with the tickets held for them).
///   2. Whatever is left goes back on public sale.
/// Must run inside IUnitOfWork.InTransactionAsync so all of it succeeds or none of it does.
/// </summary>
public sealed class InventoryReleaser(
    IInventory inventory,
    IEventRepository events,
    IOrderRepository orders,
    IWaitlistRepository waitlist,
    ITicketRepository tickets,
    IUnitOfWork unitOfWork,
    BookingSettings settings,
    TimeProvider time)
{
    /// <param name="order">The order whose tickets are coming back.</param>
    /// <param name="ev">Its event, loaded with tiers.</param>
    /// <param name="wasSold">True for a refund (counted as Sold), false for an unpaid hold (counted as Held).</param>
    /// <param name="offerToWaitlist">False when the event is cancelled or no longer on sale.</param>
    public async Task ReleaseAsync(Order order, Event ev, bool wasSold, bool offerToWaitlist, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;

        // A resale purchase used no stock: the fan's listing simply opens up again
        // (and goes to the next person on the waitlist, if there is one).
        if (order.IsResale)
        {
            var listing = await tickets.GetTrackedAsync(order.ResaleTicketId!.Value, ct);
            if (listing is null) return;
            listing.ReleaseResaleReservation(order.Id);
            await unitOfWork.CommitAsync(ct);
            if (offerToWaitlist)
                await OfferListingToWaitlistAsync(listing, ev, order.Lines[0].UnitPrice, ct);
            return;
        }

        foreach (var tierLines in order.Lines.GroupBy(l => l.TierId))
        {
            var tierId = tierLines.Key;
            var remaining = tierLines.Sum(l => l.Quantity);

            // For seated events we hand over the actual seats; for tiered events only the counts.
            var seatIds = tierLines.Where(l => l.SeatId is not null).Select(l => l.SeatId!.Value).ToList();

            if (offerToWaitlist && ev.IsOnSale(now))
            {
                while (remaining > 0)
                {
                    var entry = await waitlist.GetNextWaitingAsync(tierId, remaining, ct);
                    if (entry is null)
                        break;

                    var expires = now + settings.WaitlistOffer;
                    var key = $"waitlist-{entry.Id:N}";
                    Order offer;

                    if (ev.SeatingMode == SeatingMode.Tiered)
                    {
                        offer = Order.ForTiers(ev, entry.UserId, new Dictionary<Guid, int> { [tierId] = entry.Quantity }, key, expires, now);
                    }
                    else
                    {
                        var offeredSeatIds = seatIds.Take(entry.Quantity).ToList();
                        seatIds = seatIds.Skip(entry.Quantity).ToList();

                        var seats = await events.GetSeatsByIdsAsync(ev.Id, offeredSeatIds, ct);
                        offer = Order.ForSeats(ev, entry.UserId, seats, key, expires, now);

                        // Same seats, new owner, still Held: nobody else can grab them in between.
                        var moved = await inventory.TransferSeatsAsync(offeredSeatIds, order.Id, offer.Id, ct);
                        if (moved != offeredSeatIds.Count)
                            throw new InvalidOperationException("Seats changed while being offered to the waitlist.");
                    }

                    // Counters: a refunded ticket moves from Sold to Held. An unpaid hold simply
                    // stays Held - it now belongs to the offer instead of the old order.
                    if (wasSold)
                        await inventory.MoveSoldToHeldTierAsync(tierId, entry.Quantity, ct);

                    offer.LinkToWaitlist(entry.Id);
                    orders.Add(offer);
                    entry.Offer(offer.Id, expires, now);

                    // Save now (inside the same transaction) so the next query doesn't see this entry as Waiting.
                    await unitOfWork.CommitAsync(ct);
                    remaining -= entry.Quantity;
                }
            }

            if (remaining == 0)
                continue;

            // Nobody (else) waiting: back on public sale.
            if (wasSold)
            {
                await inventory.ReturnSoldTierAsync(tierId, remaining, ct);
                if (seatIds.Count > 0) await inventory.ReturnSoldSeatsAsync(seatIds, order.Id, ct);
            }
            else
            {
                await inventory.ReleaseTierHoldAsync(tierId, remaining, ct);
                if (seatIds.Count > 0) await inventory.ReleaseSeatsAsync(seatIds, order.Id, ct);
            }
        }
    }

    /// <summary>
    /// New tickets in a tier (the host raised its capacity): the people waiting for that tier get
    /// first pick, in order, each with a timed offer. Tiered events only. Must run inside
    /// IUnitOfWork.InTransactionAsync. Returns how many tickets were offered.
    /// </summary>
    /// <param name="newTickets">How many tickets were just added; the database check in TryHoldTierAsync has the final say.</param>
    public async Task<int> OfferNewStockToWaitlistAsync(Event ev, Guid tierId, int newTickets, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (ev.SeatingMode != SeatingMode.Tiered || !ev.IsOnSale(now))
            return 0;

        var offered = 0;
        while (true)
        {
            var available = newTickets - offered;
            if (available <= 0) break;

            var entry = await waitlist.GetNextWaitingAsync(tierId, available, ct);
            if (entry is null) break;
            if (!await inventory.TryHoldTierAsync(tierId, entry.Quantity, ct)) break; // someone bought them first

            var expires = now + settings.WaitlistOffer;
            var offer = Order.ForTiers(ev, entry.UserId, new Dictionary<Guid, int> { [tierId] = entry.Quantity },
                $"waitlist-{entry.Id:N}", expires, now);
            offer.LinkToWaitlist(entry.Id);
            orders.Add(offer);
            entry.Offer(offer.Id, expires, now);
            await unitOfWork.CommitAsync(ct);
            offered += entry.Quantity;
        }
        return offered;
    }

    /// <summary>
    /// Fair resale: offers ONE listed ticket, at face value, to the next person waiting for its tier
    /// (someone who asked for a single ticket). Returns false if nobody suitable is waiting.
    /// Must run inside IUnitOfWork.InTransactionAsync.
    /// </summary>
    public async Task<bool> OfferListingToWaitlistAsync(Ticket listing, Event ev, decimal faceValue, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (!listing.IsAvailableForResale || !ev.IsOnSale(now))
            return false;

        var entry = await waitlist.GetNextWaitingAsync(listing.TierId, 1, ct);
        if (entry is null || entry.UserId == listing.HolderUserId)
            return false;

        var expires = now + settings.WaitlistOffer;
        var offer = Order.ForResale(ev, entry.UserId, listing, faceValue, $"waitlist-{entry.Id:N}", expires, now);
        offer.LinkToWaitlist(entry.Id);
        listing.ReserveForResale(offer.Id);
        orders.Add(offer);
        entry.Offer(offer.Id, expires, now);

        await unitOfWork.CommitAsync(ct);
        return true;
    }
}
