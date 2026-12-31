using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;

namespace EventBooking.Application.Services;

/// <summary>
/// The booking flow:
///   1. CreateAsync      - hold the tickets/seats (atomic, all-or-nothing) for 10 minutes.
///   2. StartPaymentAsync- get the payment page URL (Paystack or simulated).
///   3. ConfirmPaymentAsync - ask the PROVIDER if it really succeeded, then mark paid and issue tickets.
///   4. ExpireDueAsync   - (background job) release holds nobody paid for.
///   5. RefundAsync      - money back, tickets void, tickets offered to the waitlist.
/// </summary>
public sealed class OrderService(
    IOrderRepository orders,
    IEventRepository events,
    ITicketRepository tickets,
    IWaitlistRepository waitlist,
    IUserRepository users,
    IInventory inventory,
    InventoryReleaser releaser,
    IPaymentGateway gateway,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    ResalePayouts payouts,
    BookingSettings settings,
    TimeProvider time)
{
    private const int MaxAttempts = 3;

    // ------------------------------------------------------------------
    // 1. Hold
    // ------------------------------------------------------------------

    public async Task<OrderResponse> CreateAsync(CreateOrderRequest request, string idempotencyKey, CancellationToken ct)
    {
        var userId = currentUser.UserId;

        // Same key again (double click, network retry)? Return the order we already made.
        var existing = await orders.GetByIdempotencyKeyAsync(userId, idempotencyKey, ct);
        if (existing is not null)
            return await ToResponseAsync(SameEventOrConflict(existing, request.EventId), ct);

        Order order;
        try
        {
            order = await unitOfWork.InTransactionAsync(() => HoldAsync(request, userId, idempotencyKey, ct), ct);
        }
        catch (DuplicateKeyException)
        {
            // Two identical requests at the same moment: the other one won. Return its order.
            unitOfWork.Clear();
            existing = await orders.GetByIdempotencyKeyAsync(userId, idempotencyKey, ct)
                ?? throw new ConflictException("Please try again.");
            return await ToResponseAsync(SameEventOrConflict(existing, request.EventId), ct);
        }

        return await ToResponseAsync(order, ct);
    }

    private async Task<Order> HoldAsync(CreateOrderRequest request, Guid userId, string idempotencyKey, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(request.EventId, ct) ?? throw new NotFoundException("Event", request.EventId);
        var now = Now;
        var expires = now + settings.Hold;
        Order order;

        if (ev.SeatingMode == SeatingMode.Tiered)
        {
            var quantities = request.Items
                .GroupBy(i => i.TierId)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
            order = Order.ForTiers(ev, userId, quantities, idempotencyKey, expires, now);
        }
        else
        {
            var seatIds = request.SeatIds.Distinct().ToList();
            var seats = await events.GetSeatsByIdsAsync(ev.Id, seatIds, ct);
            if (seats.Count != seatIds.Count)
                throw new NotFoundException("Seat", string.Join(", ", seatIds.Except(seats.Select(s => s.Id))));

            order = Order.ForSeats(ev, userId, seats, idempotencyKey, expires, now);

            // All seats or none: if only 3 of 4 could be held, throwing rolls the 3 back too.
            var held = await inventory.HoldSeatsAsync(seatIds, order.Id, ct);
            if (held != seatIds.Count)
                throw new ConflictException("Sorry - one of those seats was just taken. Please pick again.");
        }

        // Tier counters are kept for BOTH modes (the dashboard and "sold out" use them).
        foreach (var group in order.Lines.GroupBy(l => l.TierId))
        {
            var quantity = group.Sum(l => l.Quantity);
            if (!await inventory.TryHoldTierAsync(group.Key, quantity, ct))
            {
                var tier = ev.FindTier(group.Key);
                throw new ConflictException($"Not enough '{tier.Name}' tickets left. You can join the waitlist.");
            }
        }

        orders.Add(order);
        return order;
    }

    // ------------------------------------------------------------------
    // Viewing and cancelling
    // ------------------------------------------------------------------

    public async Task<OrderResponse> GetAsync(Guid orderId, CancellationToken ct) =>
        await ToResponseAsync(await GetOwnedAsync(orderId, ct), ct);

    public Task<IReadOnlyList<OrderSummaryResponse>> ListMineAsync(CancellationToken ct) =>
        orders.ListForUserAsync(currentUser.UserId, ct);

    /// <summary>The buyer leaves checkout: the tickets go back (or to the waitlist) right away.</summary>
    public async Task CancelAsync(Guid orderId, CancellationToken ct)
    {
        await GetOwnedAsync(orderId, ct);

        await unitOfWork.InTransactionAsync(async () =>
        {
            var order = await orders.GetByIdAsync(orderId, ct) ?? throw new NotFoundException("Order", orderId);
            var ev = await events.GetByIdAsync(order.EventId, ct) ?? throw new NotFoundException("Event", order.EventId);

            order.Cancel();
            await CloseWaitlistOfferAsync(order, ct);
            await releaser.ReleaseAsync(order, ev, wasSold: false, offerToWaitlist: true, ct);
            return true;
        }, ct);
    }

    // ------------------------------------------------------------------
    // 2. Payment
    // ------------------------------------------------------------------

    public async Task<PaymentStartResponse> StartPaymentAsync(Guid orderId, string callbackUrl, CancellationToken ct)
    {
        var order = await GetOwnedAsync(orderId, ct);

        if (order.Status != OrderStatus.Pending)
            throw new DomainException($"This order is {order.Status.ToString().ToLowerInvariant()}.");
        if (order.IsPastHold(Now))
            throw new DomainException("Your hold has ended. Please choose your tickets again.");

        // Free tickets: nothing to pay, issue them now.
        if (order.IsFree)
        {
            if (await CompleteWithRetryAsync(order.Id, ct))
                await AfterPaidAsync(order.Id, ct);
            return new PaymentStartResponse(callbackUrl, CompletedWithoutPayment: true);
        }

        // Clicking "Pay" twice re-uses the same checkout page.
        if (order.PaymentUrl is not null)
            return new PaymentStartResponse(order.PaymentUrl, CompletedWithoutPayment: false);

        if (!Uri.TryCreate(callbackUrl, UriKind.Absolute, out var callback) || callback.Scheme is not ("https" or "http"))
            throw new DomainException("Callback URL must be an absolute http(s) URL.");

        var buyer = await users.GetByIdAsync(order.UserId, ct) ?? throw new NotFoundException("User", order.UserId);
        var reference = order.NewPaymentReference();

        var init = await gateway.InitializeAsync(
            new PaymentInitRequest(reference, buyer.Email, order.Total, order.Currency, callbackUrl), ct);

        order.AttachPayment(gateway.Name, reference, init.AuthorizationUrl);
        await unitOfWork.CommitAsync(ct);

        return new PaymentStartResponse(init.AuthorizationUrl, CompletedWithoutPayment: false);
    }

    /// <summary>
    /// Called by the callback page AND by the Paystack webhook - possibly both at once, so it's
    /// idempotent: once Paid, it just says so. We never trust the browser: the provider is asked.
    /// </summary>
    public async Task<PaymentResultResponse> ConfirmPaymentAsync(string reference, CancellationToken ct)
    {
        var order = await orders.GetByReferenceAsync(reference, ct) ?? throw new NotFoundException("Payment", reference);

        if (order.Status == OrderStatus.Paid)
            return Result(order, "Payment confirmed. Your tickets are ready.");

        var verification = await gateway.VerifyAsync(reference, ct);
        if (!verification.Succeeded)
            return Result(order, verification.Message ?? "Payment was not completed.");

        // The provider says "paid" - but for the RIGHT amount in the RIGHT currency?
        if (verification.AmountMinor != Money.ToMinorUnits(order.Total) ||
            !string.Equals(verification.Currency, order.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return Result(order, "The amount paid doesn't match this order. Please contact support.");
        }

        // Pending -> issue tickets. If the hold expired first (here, or a moment ago in the
        // background job), CompleteWithRetryAsync returns false.
        var completed = order.Status == OrderStatus.Pending && await CompleteWithRetryAsync(order.Id, ct);
        if (completed)
            await AfterPaidAsync(order.Id, ct);

        unitOfWork.Clear();
        var current = await orders.GetByIdAsync(order.Id, ct) ?? order;
        if (completed || current.Status == OrderStatus.Paid)
            return Result(current, "Payment confirmed. Your tickets are ready.");

        // Money arrived after the hold expired and the tickets went back on sale (or to the
        // waitlist). We can't sell them twice, so the fair thing is an automatic refund -
        // exactly once, even if this is called again by the webhook.
        const string refundedMessage = "Your hold had expired before payment arrived, so we refunded you automatically.";
        if (current.LatePaymentRefundedAtUtc is not null)
            return Result(current, refundedMessage);

        var refund = await gateway.RefundAsync(reference, current.Total, ct);
        if (!refund.Succeeded)
            return Result(current, "Your hold expired before payment arrived. Please contact support for a refund.");

        current.MarkLatePaymentRefunded(Now);
        await unitOfWork.CommitAsync(ct);
        return Result(current, refundedMessage);
    }

    /// <summary>
    /// Marks paid + issues tickets. Retries if another request touched the order at the same moment.
    /// Returns false if the order is no longer Pending (it expired or was cancelled first).
    /// </summary>
    private async Task<bool> CompleteWithRetryAsync(Guid orderId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await unitOfWork.InTransactionAsync(() => CompleteAsync(orderId, ct), ct);
            }
            catch (ConcurrencyConflictException) when (attempt < MaxAttempts)
            {
                unitOfWork.Clear(); // e.g. the webhook and the callback page arrived together
            }
        }
    }

    private async Task<bool> CompleteAsync(Guid orderId, CancellationToken ct)
    {
        var order = await orders.GetByIdAsync(orderId, ct) ?? throw new NotFoundException("Order", orderId);
        if (order.Status == OrderStatus.Paid)
            return true;  // someone else finished it first
        if (order.Status != OrderStatus.Pending)
            return false; // expired / cancelled - the tickets are gone

        var now = Now;
        order.MarkPaid(now);

        // Fair resale: no stock moves. The fan's ticket stops working and the buyer gets a NEW code.
        if (order.IsResale)
        {
            var listing = await tickets.GetTrackedAsync(order.ResaleTicketId!.Value, ct)
                ?? throw new ConflictException("The resale ticket was lost. Please contact support.");
            listing.MarkResold(order.Id, now);
            tickets.AddRange([Ticket.Issue(order.Id, order.EventId, listing.TierId, listing.TierName, listing.SeatLabel, order.UserId, now)]);

            if (order.WaitlistEntryId is { } offerEntryId && await waitlist.GetByIdAsync(offerEntryId, ct) is { } offerEntry)
                offerEntry.Convert();
            return true;
        }

        // Held -> Sold.
        foreach (var group in order.Lines.GroupBy(l => l.TierId))
            await inventory.ConfirmTierHoldAsync(group.Key, group.Sum(l => l.Quantity), ct);

        var seatLines = order.Lines.Count(l => l.SeatId is not null);
        if (seatLines > 0 && await inventory.ConfirmSeatsAsync(order.Id, ct) != seatLines)
            throw new ConflictException("Seat hold was lost. Please contact support.");

        // One ticket per admission, each with its own random code.
        var issued = order.Lines.SelectMany(line => Enumerable.Range(0, line.Quantity).Select(_ =>
            Ticket.Issue(order.Id, order.EventId, line.TierId, line.TierName, line.SeatLabel, order.UserId, now)));
        tickets.AddRange(issued);

        if (order.WaitlistEntryId is { } entryId && await waitlist.GetByIdAsync(entryId, ct) is { } entry)
            entry.Convert();

        return true;
    }

    // ------------------------------------------------------------------
    // 4. Expiry (background job)
    // ------------------------------------------------------------------

    /// <returns>How many holds were released.</returns>
    public async Task<int> ExpireDueAsync(DateTime nowUtc, CancellationToken ct)
    {
        var expired = 0;
        foreach (var id in await orders.GetDuePendingIdsAsync(nowUtc, 100, ct))
        {
            unitOfWork.Clear();
            try
            {
                var done = await unitOfWork.InTransactionAsync(async () =>
                {
                    var order = await orders.GetByIdAsync(id, ct);
                    if (order is null || !order.IsPastHold(nowUtc))
                        return false; // paid in the meantime

                    var ev = await events.GetByIdAsync(order.EventId, ct) ?? throw new NotFoundException("Event", order.EventId);
                    order.Expire(nowUtc);
                    await CloseWaitlistOfferAsync(order, ct);
                    await releaser.ReleaseAsync(order, ev, wasSold: false, offerToWaitlist: true, ct);
                    return true;
                }, ct);

                if (done) expired++;
            }
            catch (ConcurrencyConflictException)
            {
                // The buyer's payment confirmed at this exact moment - they win, skip it.
            }
        }

        // Also retry any resale payouts that failed earlier (bank down, etc.).
        try { await payouts.PayDueAsync(ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { /* next run tries again */ }

        return expired;
    }

    // ------------------------------------------------------------------
    // 5. Refund (by the attendee)
    // ------------------------------------------------------------------

    public async Task<OrderResponse> RefundAsync(Guid orderId, CancellationToken ct)
    {
        var order = await GetOwnedAsync(orderId, ct);
        var ev = await events.GetByIdAsync(order.EventId, ct) ?? throw new NotFoundException("Event", order.EventId);

        // 1) Check every rule BEFORE touching money.
        order.EnsureCanRefund(ev.StartsAtUtc, Now, byOrganizer: false);
        var orderTickets = await tickets.GetForOrderAsync(order.Id, ct);
        if (orderTickets.Any(t => t.Status == TicketStatus.CheckedIn))
            throw new DomainException("A ticket from this order was already used.");
        if (orderTickets.Any(t => t.Status == TicketStatus.Listed))
            throw new DomainException("A ticket from this order is listed for resale. Unlist it first.");
        if (orderTickets.Any(t => t.HolderUserId != order.UserId && t.Status != TicketStatus.Void))
            throw new DomainException("You've sent a ticket from this order to a friend, so the order can't be refunded.");

        // 2) Return the money. Done before the database update: if the bank says no, nothing changes.
        await RefundMoneyAsync(order, ct);

        // 3) Void tickets and give them to the waitlist (or back on sale), all in one transaction.
        await unitOfWork.InTransactionAsync(async () =>
        {
            var fresh = await orders.GetByIdAsync(orderId, ct) ?? throw new NotFoundException("Order", orderId);
            var freshEvent = await events.GetByIdAsync(fresh.EventId, ct) ?? throw new NotFoundException("Event", fresh.EventId);

            fresh.Refund(freshEvent.StartsAtUtc, Now, byOrganizer: false);
            await tickets.VoidForOrderAsync(fresh.Id, ct);
            await releaser.ReleaseAsync(fresh, freshEvent, wasSold: true, offerToWaitlist: true, ct);
            return true;
        }, ct);

        unitOfWork.Clear();
        return await GetAsync(orderId, ct);
    }

    internal async Task RefundMoneyAsync(Order order, CancellationToken ct)
    {
        // Resale payouts already returned part of the money - only the rest is refunded.
        var amount = order.RefundableAmount;
        if (amount <= 0 || order.PaymentReference is null)
            return;

        var result = await gateway.RefundAsync(order.PaymentReference, amount, ct);
        if (!result.Succeeded)
            throw new PaymentProviderException(result.Message ?? "The payment provider refused the refund.");
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    /// <summary>After a payment: a resale sale pays the seller back straight away (retried later if it fails).</summary>
    private async Task AfterPaidAsync(Guid orderId, CancellationToken ct)
    {
        unitOfWork.Clear();
        var order = await orders.GetByIdAsync(orderId, ct);
        if (order?.ResaleTicketId is not { } ticketId)
            return;
        try { await payouts.PayOneAsync(ticketId, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { /* the background job retries */ }
        unitOfWork.Clear();
    }

    /// <summary>If this order was a waitlist offer that's ending unpaid, mark the offer expired.</summary>
    private async Task CloseWaitlistOfferAsync(Order order, CancellationToken ct)
    {
        if (order.WaitlistEntryId is { } entryId && await waitlist.GetByIdAsync(entryId, ct) is { Status: Domain.Waitlist.WaitlistStatus.Offered } entry)
            entry.ExpireOffer();
    }

    private async Task<Order> GetOwnedAsync(Guid orderId, CancellationToken ct)
    {
        var order = await orders.GetByIdAsync(orderId, ct);
        if (order is null || (order.UserId != currentUser.UserId && !currentUser.IsAdmin))
            throw new NotFoundException("Order", orderId);
        return order;
    }

    private static Order SameEventOrConflict(Order order, Guid eventId) =>
        order.EventId == eventId ? order : throw new ConflictException("This Idempotency-Key was used for another order.");

    private async Task<OrderResponse> ToResponseAsync(Order order, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(order.EventId, ct) ?? throw new NotFoundException("Event", order.EventId);
        return order.ToResponse(ev, Now);
    }

    private static PaymentResultResponse Result(Order order, string message) =>
        new(order.Id, order.Status.ToString(), order.Status == OrderStatus.Paid, message);

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
