using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Waitlist;

namespace EventBooking.Application.Services;

/// <summary>Everything an organizer does: build an event, publish it, watch sales, check people in.</summary>
public sealed class OrganizerService(
    IEventRepository events,
    IOrderRepository orders,
    ITicketRepository tickets,
    IWaitlistRepository waitlist,
    IUserRepository users,
    IDashboardQueries dashboard,
    InventoryReleaser releaser,
    OrderService orderService,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    BookingSettings settings,
    TimeProvider time)
{
    // ---------------- Building an event ----------------

    public async Task<EventResponse> CreateAsync(EventDetailsRequest request, CancellationToken ct)
    {
        await EnsureOrganizerAsync(ct);
        if (!Enum.TryParse<SeatingMode>(request.SeatingMode, ignoreCase: true, out var mode))
            throw new DomainException("Seating mode must be Tiered or Reserved.");

        var ev = Event.Create(currentUser.UserId, request.Title, request.Description, request.Venue, request.City,
            AsUtc(request.StartsAtUtc), AsUtc(request.EndsAtUtc), mode, Now);
        ev.SetCategory(ParseCategory(request.Category));
        ev.SetWhatToExpect(request.WhatToExpect);

        events.Add(ev);
        await unitOfWork.CommitAsync(ct);
        return ev.ToResponse(Now);
    }

    public async Task<EventResponse> UpdateAsync(Guid eventId, EventDetailsRequest request, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        ev.UpdateDetails(request.Title, request.Description, request.Venue, request.City,
            AsUtc(request.StartsAtUtc), AsUtc(request.EndsAtUtc), Now);
        ev.SetCategory(ParseCategory(request.Category));
        ev.SetWhatToExpect(request.WhatToExpect);
        await unitOfWork.CommitAsync(ct);
        return ev.ToResponse(Now);
    }

    public async Task<EventResponse> AddTierAsync(Guid eventId, AddTierRequest request, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        ev.AddTier(request.Name, request.Price, request.Capacity);
        await unitOfWork.CommitAsync(ct);
        return ev.ToResponse(Now);
    }

    public async Task<EventResponse> RemoveTierAsync(Guid eventId, Guid tierId, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        ev.RemoveTier(tierId);
        await unitOfWork.CommitAsync(ct);
        return ev.ToResponse(Now);
    }

    /// <summary>Reserved events: generate a block of seats, e.g. rows A-E x 20 seats in tier "VIP".</summary>
    public async Task<SeatMapResponse> AddSeatSectionAsync(Guid eventId, AddSeatSectionRequest request, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        var existing = await events.GetSeatLabelsAsync(eventId, ct);

        var seats = Seat.CreateSection(ev, request.TierId, request.FromRow[0], request.ToRow[0], request.SeatsPerRow, existing);
        events.AddSeats(seats);
        await unitOfWork.CommitAsync(ct); // seats + the tier's new capacity, together

        var all = await events.GetSeatsAsync(eventId, ct);
        return new SeatMapResponse(ev.Id, ev.Tiers.OrderBy(t => t.SortOrder).Select(t => t.ToResponse()).ToList(),
            all.Select(s => s.ToResponse()).ToList());
    }

    public async Task<EventResponse> PublishAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        ev.Publish(Now);
        await unitOfWork.CommitAsync(ct);
        return ev.ToResponse(Now);
    }

    /// <summary>
    /// Cancels the event: every paid order is refunded, every ticket voided, open checkouts and
    /// waitlist places closed. Returns a short summary. Each refund is its own step, so one failed
    /// refund doesn't undo the others (the organizer can run cancel again to retry the failures).
    /// </summary>
    public async Task<string> CancelAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        if (ev.Status != EventStatus.Cancelled)
        {
            ev.Cancel();
            await unitOfWork.CommitAsync(ct);
        }

        int refunded = 0, failed = 0;
        foreach (var orderId in await orders.GetIdsForEventAsync(eventId, OrderStatus.Paid, ct))
        {
            unitOfWork.Clear();
            var order = await orders.GetByIdAsync(orderId, ct);
            if (order is null) continue;

            try
            {
                await orderService.RefundMoneyAsync(order, ct);
                order.Refund(ev.StartsAtUtc, Now, byOrganizer: true);
                await unitOfWork.InTransactionAsync(async () =>
                {
                    await tickets.VoidForOrderAsync(order.Id, ct);
                    return true;
                }, ct);
                refunded++;
            }
            catch (PaymentProviderException)
            {
                failed++;
            }
        }

        // Open checkouts and waitlist offers: release the holds (no waitlist - the event is off).
        foreach (var orderId in await orders.GetIdsForEventAsync(eventId, OrderStatus.Pending, ct))
        {
            unitOfWork.Clear();
            await unitOfWork.InTransactionAsync(async () =>
            {
                var order = await orders.GetByIdAsync(orderId, ct);
                var current = await events.GetByIdAsync(eventId, ct);
                if (order is null || current is null || order.Status != OrderStatus.Pending) return false;

                order.Cancel();
                await releaser.ReleaseAsync(order, current, wasSold: false, offerToWaitlist: false, ct);
                return true;
            }, ct);
        }

        unitOfWork.Clear();
        foreach (var entry in await waitlist.GetActiveForEventAsync(eventId, ct))
        {
            if (entry.Status == WaitlistStatus.Offered) entry.ExpireOffer();
            else entry.Leave();
        }
        await unitOfWork.CommitAsync(ct);

        return failed == 0
            ? $"Event cancelled. {refunded} order(s) refunded."
            : $"Event cancelled. {refunded} order(s) refunded, {failed} refund(s) failed - run cancel again to retry.";
    }

    // ---------------- Watching sales ----------------

    public async Task<IReadOnlyList<EventSummaryResponse>> ListMineAsync(CancellationToken ct)
    {
        await EnsureOrganizerAsync(ct);
        return currentUser.IsAdmin
            ? await events.GetAllAsync(ct)                       // admins manage every organizer's events
            : await events.GetByOrganizerAsync(currentUser.UserId, ct);
    }

    /// <summary>
    /// All-in pricing: buyers paid exactly the listed price. Our service fee comes out of that,
    /// so the organizer sees Revenue - ServiceFee = NetPayout.
    /// </summary>
    public async Task<EventDashboardResponse> GetDashboardAsync(Guid eventId, CancellationToken ct)
    {
        var d = await dashboard.GetDashboardAsync(await GetOwnedAsync(eventId, ct), ct);
        var fee = Fees.Service(d.Revenue, d.PaidTickets, settings);
        return d with
        {
            ServiceFeePercent = settings.ServiceFeePercent, ServiceFeePerTicket = settings.ServiceFeePerTicket,
            ServiceFee = fee, NetPayout = d.Revenue - fee
        };
    }

    public async Task<PagedResult<AttendeeResponse>> GetAttendeesAsync(Guid eventId, string? search, int page, int pageSize, CancellationToken ct)
    {
        await GetOwnedAsync(eventId, ct);
        return await dashboard.GetAttendeesAsync(eventId, string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            Math.Max(page, 1), Math.Clamp(pageSize, 1, 100), ct);
    }

    // ---------------- At the door ----------------

    /// <summary>
    /// Scans a ticket. The "Valid -> CheckedIn" change is ONE SQL statement, so if the same QR
    /// code is scanned at two doors at the same second, exactly one scan says "Admitted".
    /// </summary>
    public async Task<CheckInResponse> CheckInAsync(Guid eventId, string code, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        if (ev.Status != EventStatus.Published)
            return new CheckInResponse(false, "This event is not published.", null, null, null);

        code = code.Trim().ToUpperInvariant();
        var admitted = await tickets.TryCheckInAsync(eventId, code, currentUser.UserId, Now, ct);
        var ticket = await tickets.GetByCodeAsync(eventId, code, ct);

        if (ticket is null)
            return new CheckInResponse(false, "No ticket with this code for this event.", null, null, null);

        var holder = (await users.GetByIdAsync(ticket.HolderUserId, ct))?.FullName;

        if (admitted)
            return new CheckInResponse(true, "Admitted. Enjoy the event!", ticket.TierName, ticket.SeatLabel, holder);

        var message = ticket.Status switch
        {
            TicketStatus.CheckedIn => $"Already used at {ticket.CheckedInAtUtc:HH:mm} UTC.",
            TicketStatus.Void => "This ticket was refunded, resold or cancelled.",
            TicketStatus.Listed => "This ticket is listed for resale - the holder must unlist it first.",
            _ => "Ticket could not be checked in. Please try again."
        };
        return new CheckInResponse(false, message, ticket.TierName, ticket.SeatLabel, holder);
    }

    // ---------------- Helpers ----------------

    private async Task EnsureOrganizerAsync(CancellationToken ct)
    {
        var user = await users.GetByIdAsync(currentUser.UserId, ct) ?? throw new AuthenticationFailedException();
        if (!user.CanOrganize)
            throw new ForbiddenException("Only organizer accounts can manage events.");
    }

    /// <summary>The event, if the current user organizes it (admins can manage any). 404 otherwise.</summary>
    private async Task<Event> GetOwnedAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct);
        if (ev is null || (ev.OrganizerId != currentUser.UserId && !currentUser.IsAdmin))
            throw new NotFoundException("Event", eventId);
        return ev;
    }

    private static EventCategory ParseCategory(string? value) =>
        string.IsNullOrWhiteSpace(value) ? EventCategory.Other
        : Enum.TryParse<EventCategory>(value.Trim(), ignoreCase: true, out var c) && Enum.IsDefined(c) ? c
        : throw new DomainException($"Unknown category '{value}'.");

    /// <summary>JSON dates without "Z" arrive as Unspecified; we treat them as UTC.</summary>
    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value, DateTimeKind.Utc);

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
