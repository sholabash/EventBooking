using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Orders;

namespace EventBooking.Application.Services;

/// <summary>
/// Squad tickets - "go together, pay separately".
///   1. The leader holds N tickets as usual, then turns the checkout into a squad (StartAsync).
///      The hold is extended so friends have time.
///   2. Friends open the squad link and claim ONE share each (JoinAsync): one ticket moves out of
///      the leader's order into a new Pending order in the friend's name. Same hold end.
///   3. Everyone pays their own order with the normal payment flow. The leader can also pay
///      for any shares nobody claimed ("cover the rest").
/// Because each share is a normal order, expiry, refunds and the waitlist all keep working unchanged.
/// </summary>
public sealed class SquadService(
    IOrderRepository orders,
    IEventRepository events,
    IUserRepository users,
    IInventory inventory,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    BookingSettings settings,
    TimeProvider time)
{
    private const int MaxAttempts = 3;

    /// <summary>Turns my Pending checkout into a squad. Calling it again returns the same squad.</summary>
    public async Task<OrderResponse> StartAsync(Guid orderId, CancellationToken ct)
    {
        var order = await orders.GetByIdAsync(orderId, ct);
        if (order is null || order.UserId != currentUser.UserId)
            throw new NotFoundException("Order", orderId);
        var ev = await events.GetByIdAsync(order.EventId, ct) ?? throw new NotFoundException("Event", order.EventId);

        if (order.SquadCode is null)
        {
            var code = Order.NewSquadCode();
            while ((await orders.GetSquadAsync(code, ct)).Count > 0) // 40 random bits: practically never loops
                code = Order.NewSquadCode();

            order.StartSquad(code, Now + settings.Squad, Now);
            await unitOfWork.CommitAsync(ct);
        }

        return order.ToResponse(ev, Now);
    }

    /// <summary>The squad page: who's in, who has paid, how many shares are still open.</summary>
    public async Task<SquadResponse> GetAsync(string code, CancellationToken ct)
    {
        code = Normalize(code);
        var squad = await orders.GetSquadAsync(code, ct);
        var pool = squad.FirstOrDefault(o => o.IsSquadPool) ?? throw new NotFoundException("Squad", code);
        var ev = await events.GetByIdAsync(pool.EventId, ct) ?? throw new NotFoundException("Event", pool.EventId);
        var now = Now;
        var me = currentUser.OptionalUserId;

        var live = squad.Where(o => o.Status is OrderStatus.Pending or OrderStatus.Paid).ToList();
        var members = new List<SquadMemberResponse>();
        foreach (var o in live)
        {
            var name = (await users.GetByIdAsync(o.UserId, ct))?.FullName ?? "Friend";
            var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Friend";
            // The leader's order also holds the unclaimed shares; the leader personally has one of them.
            var tickets = o.IsSquadPool && o.Status == OrderStatus.Pending ? 1 : o.TicketCount;
            members.Add(new SquadMemberResponse(first, o.Status.ToString(), tickets, o.IsSquadPool, o.UserId == me));
        }

        var canClaim = pool.Status == OrderStatus.Pending && !pool.IsPastHold(now) && pool.PaymentReference is null && ev.IsOnSale(now);
        var openShares = canClaim ? Math.Max(0, pool.TicketCount - 1) : 0;
        var leaderFirst = members.FirstOrDefault(m => m.IsLeader)?.FirstName ?? "Your friend";
        var myOrder = me is null ? null : squad.FirstOrDefault(o => o.UserId == me && (o.IsSquadPool || o.Status is OrderStatus.Pending or OrderStatus.Paid));

        return new SquadResponse(
            code, ev.Id, ev.Title, ev.Venue, ev.StartsAtUtc, pool.Currency,
            SharePrice: pool.Lines.Count > 0 ? pool.Lines[^1].UnitPrice : 0,
            LeaderFirstName: leaderFirst,
            ExpiresAtUtc: pool.ExpiresAtUtc,
            Open: openShares > 0,
            TotalTickets: live.Sum(o => o.TicketCount),
            PaidTickets: live.Where(o => o.Status == OrderStatus.Paid).Sum(o => o.TicketCount),
            ClaimedTickets: live.Count(o => !o.IsSquadPool),
            OpenShares: openShares,
            Members: members,
            MyOrderId: myOrder?.Id);
    }

    /// <summary>Claims one share for me. Safe to call twice: returns my existing share.</summary>
    public async Task<OrderResponse> JoinAsync(string code, CancellationToken ct)
    {
        code = Normalize(code);
        var userId = currentUser.UserId;
        Guid myOrderId;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                myOrderId = await unitOfWork.InTransactionAsync(() => ClaimAsync(code, userId, ct), ct);
                break;
            }
            catch (ConcurrencyConflictException) when (attempt < MaxAttempts)
            {
                unitOfWork.Clear(); // two friends claimed at the same moment - try again with fresh data
            }
            catch (ConcurrencyConflictException)
            {
                throw new ConflictException("Lots of people are joining right now. Please try again.");
            }
            catch (DuplicateKeyException)
            {
                unitOfWork.Clear();
                throw new ConflictException("You already have a share in this squad.");
            }
        }

        unitOfWork.Clear();
        var order = await orders.GetByIdAsync(myOrderId, ct) ?? throw new NotFoundException("Order", myOrderId);
        var ev = await events.GetByIdAsync(order.EventId, ct) ?? throw new NotFoundException("Event", order.EventId);
        return order.ToResponse(ev, Now);
    }

    private async Task<Guid> ClaimAsync(string code, Guid userId, CancellationToken ct)
    {
        var squad = await orders.GetSquadAsync(code, ct);
        var pool = squad.FirstOrDefault(o => o.IsSquadPool) ?? throw new NotFoundException("Squad", code);

        if (pool.UserId == userId)
            return pool.Id;

        var mine = squad.FirstOrDefault(o => o.UserId == userId);
        if (mine is { Status: OrderStatus.Pending or OrderStatus.Paid })
            return mine.Id;
        if (mine is not null)
            throw new ConflictException("Your share in this squad has ended. Ask your friend to start a new squad.");

        var ev = await events.GetByIdAsync(pool.EventId, ct) ?? throw new NotFoundException("Event", pool.EventId);
        var member = pool.SplitShareFor(ev, userId, Now);

        // Reserved seating: the actual seat changes hands, still Held, so nobody else can grab it.
        if (member.Lines[0].SeatId is { } seatId &&
            await inventory.TransferSeatsAsync([seatId], pool.Id, member.Id, ct) != 1)
            throw new ConflictException("That seat changed a moment ago. Please try again.");

        // Tier counters don't change: the ticket was Held before and is still Held, just by another order.
        orders.Add(member);
        return member.Id;
    }

    private static string Normalize(string code) => (code ?? "").Trim().ToUpperInvariant();

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
