using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;

namespace EventBooking.Application.Services;

/// <summary>
/// Fair resale. Can't make it? List your ticket - right up to the show, even after refunds close.
///   - Face value only: a buyer pays exactly what the seller paid. No touts, no mark-ups.
///   - The waitlist goes first: the next person waiting for that tier gets a time-limited offer.
///   - When the buyer pays, the seller's ticket stops working, the buyer gets a NEW code, and the
///     seller's money is returned (ResalePayouts). No new stock is created, so no overselling.
/// </summary>
public sealed class ResaleService(
    ITicketRepository tickets,
    IOrderRepository orders,
    IEventRepository events,
    InventoryReleaser releaser,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    BookingSettings settings,
    TimeProvider time)
{
    /// <summary>What a reseller gets back: face value minus the resale fee (ResaleFeePercent), rounded to whole kobo.</summary>
    public static decimal SellerPayout(decimal faceValue, BookingSettings settings) =>
        faceValue - Math.Round(faceValue * settings.ResaleFeePercent / 100m, 2, MidpointRounding.AwayFromZero);

    public async Task<ResaleActionResponse> ListAsync(Guid ticketId, CancellationToken ct)
    {
        var ticket = await GetMineTrackedAsync(ticketId, ct);
        var ev = await events.GetByIdAsync(ticket.EventId, ct) ?? throw new NotFoundException("Event", ticket.EventId);
        var now = Now;

        if (!ev.IsOnSale(now))
            throw new DomainException("Resale is closed for this event.");

        var order = await orders.GetByIdAsync(ticket.OrderId, ct) ?? throw new NotFoundException("Order", ticket.OrderId);
        if (order.Status != OrderStatus.Paid)
            throw new DomainException("Only tickets from a paid order can be resold.");
        // Resale money goes back to the card that bought the ticket - so a ticket a friend sent
        // you can be passed on with "Send to a friend", but not sold.
        if (order.UserId != ticket.HolderUserId)
            throw new DomainException("A ticket a friend sent you can't be resold. You can send it to someone else instead.");

        // While the tier is still on sale AND refunds are open, a refund is simpler for everyone.
        var tier = ev.FindTier(ticket.TierId);
        if (tier.Available > 0 && order.CanBeRefundedByAttendee(ev.StartsAtUtc, now))
            throw new DomainException("This tier isn't sold out yet, so you can simply request a refund instead.");

        var faceValue = FaceValue(order, ticket);
        ticket.ListForResale(now);

        var offered = await unitOfWork.InTransactionAsync(async () =>
        {
            await unitOfWork.CommitAsync(ct);
            return await releaser.OfferListingToWaitlistAsync(ticket, ev, faceValue, ct);
        }, ct);

        var price = Format(faceValue, ev.Currency);
        var back = Format(SellerPayout(faceValue, settings), ev.Currency);
        var fee = settings.ResaleFeePercent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return new ResaleActionResponse(ticket.Id, ticket.Status.ToString(), offered
            ? $"Listed at face value ({price}). Someone on the waitlist has first pick - you get {back} back ({price} minus our {fee}% resale fee) as soon as they pay."
            : $"Listed at face value ({price}). You get {back} back ({price} minus our {fee}% resale fee) as soon as someone buys it. You can unlist any time before that.");
    }

    public async Task<ResaleActionResponse> UnlistAsync(Guid ticketId, CancellationToken ct)
    {
        var ticket = await GetMineTrackedAsync(ticketId, ct);
        ticket.Unlist();
        try
        {
            await unitOfWork.CommitAsync(ct);
        }
        catch (ConcurrencyConflictException)
        {
            throw new ConflictException("Someone started buying this ticket a moment ago. Try again in a few minutes.");
        }
        return new ResaleActionResponse(ticket.Id, ticket.Status.ToString(), "Unlisted. Your ticket works again.");
    }

    /// <summary>Holds the oldest open listing in a tier for me (10 minutes) as a normal Pending order.</summary>
    public async Task<OrderResponse> BuyAsync(Guid eventId, Guid tierId, string idempotencyKey, CancellationToken ct)
    {
        var userId = currentUser.UserId;
        var existing = await orders.GetByIdempotencyKeyAsync(userId, idempotencyKey, ct);
        if (existing is null)
        {
            try
            {
                existing = await unitOfWork.InTransactionAsync(async () =>
                {
                    var ev = await events.GetByIdAsync(eventId, ct) ?? throw new NotFoundException("Event", eventId);
                    var listing = await tickets.GetNextListingAsync(eventId, tierId, userId, ct)
                        ?? throw new ConflictException("No resale tickets left in this tier. Join the waitlist to get the next one.");
                    var sellerOrder = await orders.GetByIdAsync(listing.OrderId, ct) ?? throw new NotFoundException("Order", listing.OrderId);

                    var now = Now;
                    var order = Order.ForResale(ev, userId, listing, FaceValue(sellerOrder, listing), idempotencyKey, now + settings.Hold, now);
                    listing.ReserveForResale(order.Id);
                    orders.Add(order);
                    return order;
                }, ct);
            }
            catch (ConcurrencyConflictException)
            {
                throw new ConflictException("Someone grabbed that resale ticket a moment ago. Please try again.");
            }
            catch (DuplicateKeyException)
            {
                unitOfWork.Clear();
                existing = await orders.GetByIdempotencyKeyAsync(userId, idempotencyKey, ct) ?? throw new ConflictException("Please try again.");
            }
        }

        if (existing.EventId != eventId)
            throw new ConflictException("This Idempotency-Key was used for another order.");
        var e = await events.GetByIdAsync(existing.EventId, ct) ?? throw new NotFoundException("Event", existing.EventId);
        return existing.ToResponse(e, Now);
    }

    /// <summary>What the seller paid for this ticket - the only price it can be resold for.</summary>
    internal static decimal FaceValue(Order sellerOrder, Ticket ticket)
    {
        var line = sellerOrder.Lines.FirstOrDefault(l => l.TierId == ticket.TierId && l.SeatLabel == ticket.SeatLabel)
                   ?? sellerOrder.Lines.FirstOrDefault(l => l.TierId == ticket.TierId)
                   ?? throw new DomainException("Couldn't find what was paid for this ticket.");
        return line.UnitPrice;
    }

    private async Task<Ticket> GetMineTrackedAsync(Guid ticketId, CancellationToken ct)
    {
        var ticket = await tickets.GetTrackedAsync(ticketId, ct);
        if (ticket is null || ticket.HolderUserId != currentUser.UserId)
            throw new NotFoundException("Ticket", ticketId);
        return ticket;
    }

    private static string Format(decimal amount, string currency) =>
        currency == "NGN" ? $"₦{amount:N0}" : $"{currency} {amount:N2}";

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}

/// <summary>
/// Sends a seller their money once their resold ticket is paid for. Runs right after the buyer's
/// payment and again from the background job, so a failed payout is retried. A "payout started"
/// mark is saved (with a row-version check) BEFORE calling the bank, so two runs can't pay twice.
/// </summary>
public sealed class ResalePayouts(
    ITicketRepository tickets,
    IOrderRepository orders,
    IPaymentGateway gateway,
    IUnitOfWork unitOfWork,
    BookingSettings settings,
    TimeProvider time)
{
    public async Task<int> PayDueAsync(CancellationToken ct)
    {
        var paid = 0;
        foreach (var id in await tickets.GetPayoutsDueAsync(20, ct))
            if (await PayOneAsync(id, ct)) paid++;
        return paid;
    }

    public async Task<bool> PayOneAsync(Guid ticketId, CancellationToken ct)
    {
        unitOfWork.Clear();
        var ticket = await tickets.GetTrackedAsync(ticketId, ct);
        if (ticket is null || ticket.ResoldAtUtc is null || ticket.SellerPaidOutAtUtc is not null || ticket.SellerPayoutStartedAtUtc is not null)
            return false;
        var order = await orders.GetByIdAsync(ticket.OrderId, ct);
        if (order is null)
            return false;

        // 1) Claim the payout.
        ticket.StartSellerPayout(Now);
        try { await unitOfWork.CommitAsync(ct); }
        catch (ConcurrencyConflictException) { return false; } // another run is paying it

        // The seller's order was already fully refunded (e.g. the event was cancelled): nothing more is due.
        if (order.Status != OrderStatus.Paid)
        {
            ticket.FinishSellerPayout(succeeded: true, Now);
            await unitOfWork.CommitAsync(ct);
            return false;
        }

        // 2) Money back to the seller's original payment (a partial refund of their order).
        // The buyer paid face value; the seller gets that minus our resale fee.
        var amount = ResaleService.SellerPayout(ResaleService.FaceValue(order, ticket), settings);
        var ok = true;
        if (amount > 0 && order.PaymentReference is not null)
        {
            try { ok = (await gateway.RefundAsync(order.PaymentReference, amount, ct)).Succeeded; }
            catch (Exception) when (!ct.IsCancellationRequested) { ok = false; }
        }

        // 3) Record it (or release the claim so the background job retries).
        ticket.FinishSellerPayout(ok, Now);
        if (ok) order.RecordResaleRefund(amount);
        await unitOfWork.CommitAsync(ct);
        return ok;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
