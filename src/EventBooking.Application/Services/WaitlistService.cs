using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Waitlist;

namespace EventBooking.Application.Services;

/// <summary>Joining and leaving the queue for a sold-out tier. Offers are made by InventoryReleaser.</summary>
public sealed class WaitlistService(
    IWaitlistRepository waitlist,
    IEventRepository events,
    IOrderRepository orders,
    InventoryReleaser releaser,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider time)
{
    public async Task<WaitlistEntryResponse> JoinAsync(Guid eventId, JoinWaitlistRequest request, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct) ?? throw new NotFoundException("Event", eventId);
        ev.EnsureOnSale(time.GetUtcNow().UtcDateTime);

        var tier = ev.FindTier(request.TierId);
        if (tier.Available >= request.Quantity)
            throw new DomainException("Those tickets are still available - you can buy them now.");

        if (await waitlist.HasActiveEntryAsync(currentUser.UserId, tier.Id, ct))
            throw new ConflictException("You're already on the waitlist for this tier.");

        var entry = WaitlistEntry.Join(ev.Id, tier.Id, currentUser.UserId, request.Quantity, time.GetUtcNow().UtcDateTime);
        waitlist.Add(entry);

        try
        {
            await unitOfWork.CommitAsync(ct);
        }
        catch (DuplicateKeyException ex)
        {
            throw new ConflictException("You're already on the waitlist for this tier.", ex);
        }

        return (await waitlist.ListForUserAsync(currentUser.UserId, ct)).First(e => e.Id == entry.Id);
    }

    public Task<IReadOnlyList<WaitlistEntryResponse>> ListMineAsync(CancellationToken ct) =>
        waitlist.ListForUserAsync(currentUser.UserId, ct);

    /// <summary>Leave the queue. If you held an offer, those tickets go to the next person straight away.</summary>
    public async Task LeaveAsync(Guid entryId, CancellationToken ct)
    {
        await unitOfWork.InTransactionAsync(async () =>
        {
            var entry = await waitlist.GetByIdAsync(entryId, ct);
            if (entry is null || entry.UserId != currentUser.UserId)
                throw new NotFoundException("Waitlist entry", entryId);

            var offerOrderId = entry.Status == WaitlistStatus.Offered ? entry.OfferOrderId : null;
            entry.Leave();

            if (offerOrderId is { } orderId && await orders.GetByIdAsync(orderId, ct) is { Status: OrderStatus.Pending } offer)
            {
                var ev = await events.GetByIdAsync(offer.EventId, ct) ?? throw new NotFoundException("Event", offer.EventId);
                offer.Cancel();
                await unitOfWork.CommitAsync(ct); // so the releaser doesn't pick this entry again
                await releaser.ReleaseAsync(offer, ev, wasSold: false, offerToWaitlist: true, ct);
            }

            return true;
        }, ct);
    }
}
