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
    IInventory inventory,
    IEmailSender email,
    IActivityLog activity,
    InventoryReleaser releaser,
    ScannerService scanner,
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
        if (request.RequireNamedTickets is { } named) ev.SetRequireNamedTickets(named);
        if (request.AdmissionType is { } admission)
            ev.SetAdmissionType(Enum.TryParse<AdmissionType>(admission, ignoreCase: true, out var admissionType) ? admissionType
                : throw new DomainException("Choose tickets, passes or invites."));
        if (request.IsPrivate is { } isPrivate) ev.SetPrivate(isPrivate);

        events.Add(ev);
        await unitOfWork.CommitAsync(ct);
        return ev.ToResponse(Now);
    }

    /// <summary>
    /// Edit an event - also after it's on sale (things change: a new venue, a later start).
    /// If the date, time or place of a published event changes, every ticket holder gets an email.
    /// </summary>
    public async Task<EventResponse> UpdateAsync(Guid eventId, EventDetailsRequest request, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        var before = (ev.StartsAtUtc, ev.EndsAtUtc, ev.Venue, ev.City);

        ev.UpdateDetails(request.Title, request.Description, request.Venue, request.City,
            AsUtc(request.StartsAtUtc), AsUtc(request.EndsAtUtc), Now);
        ev.SetCategory(ParseCategory(request.Category));
        ev.SetWhatToExpect(request.WhatToExpect);
        if (request.RequireNamedTickets is { } named) ev.SetRequireNamedTickets(named);
        if (request.AdmissionType is { } admission)
            ev.SetAdmissionType(Enum.TryParse<AdmissionType>(admission, ignoreCase: true, out var admissionType) ? admissionType
                : throw new DomainException("Choose tickets, passes or invites."));
        if (request.IsPrivate is { } isPrivate) ev.SetPrivate(isPrivate);
        await unitOfWork.CommitAsync(ct);

        var moved = before != (ev.StartsAtUtc, ev.EndsAtUtc, ev.Venue, ev.City);
        if (moved && ev.Status == EventStatus.Published)
            await TellHoldersAboutChangeAsync(ev, before.StartsAtUtc, before.Venue, before.City, ct);

        return ev.ToResponse(Now);
    }

    /// <summary>
    /// Change a tier while the event is live: rename it any time; change its price only before
    /// anyone buys (everyone in a tier pays the same); change how many tickets it has, but never
    /// below what's already sold or being paid for. Extra tickets go to the waitlist first.
    /// </summary>
    public async Task<EventResponse> UpdateTierAsync(Guid eventId, Guid tierId, UpdateTierRequest request, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        if (ev.Status == EventStatus.Cancelled)
            throw new DomainException("A cancelled event can't be changed.");
        var tier = ev.Tiers.FirstOrDefault(t => t.Id == tierId) ?? throw new NotFoundException("Tier", tierId);

        if (request.Name is { } name && name.Trim() != tier.Name)
        {
            ev.RenameTier(tierId, name);
            await unitOfWork.CommitAsync(ct);
        }

        if (request.Price is { } price && price != tier.Price)
        {
            Money.EnsureValidPrice(price);
            if (!await inventory.TrySetTierPriceAsync(tierId, price, ct))
                throw new DomainException($"People have already bought or are paying for {tier.Name} tickets, so its price can't change. " +
                                          "Add a new tier instead, e.g. \"Late entry\" at the new price.");
        }

        var added = 0;
        if (request.Capacity is { } capacity && capacity != tier.Capacity)
        {
            if (ev.SeatingMode == SeatingMode.Reserved)
                throw new DomainException("In a seat-map event, a tier's size comes from its seats.");
            if (!await inventory.TrySetTierCapacityAsync(tierId, capacity, ct))
                throw new DomainException($"{tier.Sold + tier.Held:N0} {tier.Name} tickets are already sold or being paid for, " +
                                          "so it can't have fewer than that.");
            added = capacity - tier.Capacity;
        }

        // Price and size were changed straight in SQL (safe while people are buying), so the
        // automatic activity feed can't see them: add those lines here.
        var lines = new List<string>();
        if (request.Price is { } newPrice && newPrice != tier.Price)
            lines.Add($"{tier.Name}: price {(tier.Price == 0 ? "free" : $"₦{tier.Price:N0}")} → {(newPrice == 0 ? "free" : $"₦{newPrice:N0}")}");
        if (added != 0)
            lines.Add($"{tier.Name}: {tier.Capacity:N0} → {tier.Capacity + added:N0} places");
        foreach (var line in lines)
            activity.Add(Domain.Admin.ActivityEntry.Create(Domain.Admin.ActivityArea.Event, "tier.changed", line,
                currentUser.UserId, ev.Id, important: line.Contains("price"), Now));
        if (lines.Count > 0)
            await unitOfWork.CommitAsync(ct);

        // The counters were changed straight in the database: read the event again.
        unitOfWork.Clear();
        ev = await GetOwnedAsync(eventId, ct);

        if (added > 0 && ev.Status == EventStatus.Published)
        {
            var fresh = ev;
            await unitOfWork.InTransactionAsync(() => releaser.OfferNewStockToWaitlistAsync(fresh, tierId, added, ct), ct);
            unitOfWork.Clear();
            ev = await GetOwnedAsync(eventId, ct);
        }

        return ev.ToResponse(Now);
    }

    private async Task TellHoldersAboutChangeAsync(Event ev, DateTime oldStartUtc, string oldVenue, string oldCity, CancellationToken ct)
    {
        var lagos = TimeSpan.FromHours(1);
        string When(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(lagos)
            .ToString("dddd d MMMM yyyy, h:mm tt", System.Globalization.CultureInfo.GetCultureInfo("en-GB"));

        var changes = new List<string>();
        if (ev.StartsAtUtc != oldStartUtc) changes.Add($"New time: {When(ev.StartsAtUtc)} (was {When(oldStartUtc)})");
        if (ev.Venue != oldVenue || ev.City != oldCity) changes.Add($"New place: {ev.Venue}, {ev.City} (was {oldVenue}, {oldCity})");
        if (changes.Count == 0) changes.Add($"Updated time: {When(ev.StartsAtUtc)} to {When(ev.EndsAtUtc)}");

        var subject = $"{ev.Title} has changed";
        var text = $"Hi,\n\nThe host of {ev.Title} has changed the event details:\n\n" +
                   string.Join("\n", changes.Select(c => "- " + c)) +
                   "\n\nYour ticket still works - nothing to do if you can still go. " +
                   "If you can't, open My tickets on Bash Event to request a refund or resell it at face value.\n\nBash Event";
        var html = $"<p>Hi,</p><p>The host of <strong>{System.Net.WebUtility.HtmlEncode(ev.Title)}</strong> has changed the event details:</p><ul>" +
                   string.Concat(changes.Select(c => $"<li>{System.Net.WebUtility.HtmlEncode(c)}</li>")) +
                   "</ul><p>Your ticket still works - nothing to do if you can still go. If you can't, open <strong>My tickets</strong> " +
                   "on Bash Event to request a refund or resell it at face value.</p><p>Bash Event</p>";

        foreach (var holder in await dashboard.GetTicketHolderContactsAsync(ev.Id, ct))
        {
            try { await email.SendAsync(holder.Email, subject, text, html, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { /* one bad address mustn't block the rest */ }
        }
    }

    /// <summary>Draft seat-map event -> plain ticket counts. Seats are deleted; each tier keeps its seat count as tickets.</summary>
    public async Task<EventResponse> SwitchToTicketCountsAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        ev.SwitchToTicketCounts();
        await unitOfWork.InTransactionAsync(async () =>
        {
            await events.DeleteSeatsAsync(ev.Id, ct);
            await unitOfWork.CommitAsync(ct);
            return true;
        }, ct);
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
        return await scanner.AdmitAsync(ev, code, currentUser.UserId, firstNameOnly: false, ct);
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
