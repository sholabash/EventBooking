using EventBooking.Domain.Common;
using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Tickets;

namespace EventBooking.Application.Services;

public sealed class TicketService(
    ITicketRepository tickets,
    IEventRepository events,
    IUserRepository users,
    IQrCodeGenerator qr,
    IWalletPassIssuer wallet,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider time)
{
    // ---------------- Name on the ticket ----------------

    public async Task<TicketResponse> SetGuestNameAsync(Guid ticketId, SetGuestNameRequest request, CancellationToken ct)
    {
        var ticket = await tickets.GetTrackedAsync(ticketId, ct);
        if (ticket is null || ticket.HolderUserId != currentUser.UserId)
            throw new NotFoundException("Ticket", ticketId);
        var ev = await events.GetByIdAsync(ticket.EventId, ct) ?? throw new NotFoundException("Event", ticket.EventId);

        ticket.SetGuestName(currentUser.UserId, request.Name, ev.NamesLockAtUtc, ev.StartsAtUtc, Now);
        await CommitAsync(ct);
        return (await tickets.ListForUserAsync(currentUser.UserId, ct)).First(t => t.Id == ticketId);
    }

    // ---------------- Send to a friend ----------------

    /// <summary>Makes a share link for one of MY unused tickets (a new link replaces the old one).</summary>
    public async Task<TicketShareResponse> ShareAsync(Guid ticketId, CancellationToken ct)
    {
        var ticket = await tickets.GetTrackedAsync(ticketId, ct);
        if (ticket is null || ticket.HolderUserId != currentUser.UserId)
            throw new NotFoundException("Ticket", ticketId);
        var ev = await events.GetByIdAsync(ticket.EventId, ct) ?? throw new NotFoundException("Event", ticket.EventId);
        if (ev.Status != Domain.Events.EventStatus.Published)
            throw new DomainException("This event isn't on any more, so its tickets can't be sent.");

        var token = ticket.OpenShareLink(currentUser.UserId, ev.StartsAtUtc, Now);
        await CommitAsync(ct);
        return new TicketShareResponse(token);
    }

    public async Task CancelShareAsync(Guid ticketId, CancellationToken ct)
    {
        var ticket = await tickets.GetTrackedAsync(ticketId, ct);
        if (ticket is null || ticket.HolderUserId != currentUser.UserId)
            throw new NotFoundException("Ticket", ticketId);
        ticket.CloseShareLink();
        await CommitAsync(ct);
    }

    /// <summary>The friend opens the link (signed in or not): which ticket is this, from whom?</summary>
    public async Task<SharedTicketResponse> PreviewSharedAsync(string token, CancellationToken ct)
    {
        var ticket = await FindSharedAsync(token, ct);
        if (ticket is null)
            return new SharedTicketResponse(false, "This ticket link has been used or cancelled. Ask your friend for a new one.",
                null, null, null, null, null, null, null, null);

        var ev = await events.GetByIdAsync(ticket.EventId, ct);
        var sender = (await users.GetByIdAsync(ticket.HolderUserId, ct))?.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var works = ev is not null && ev.Status == Domain.Events.EventStatus.Published && ev.StartsAtUtc > Now &&
                    ticket.Status == TicketStatus.Valid;
        var isYours = currentUser.OptionalUserId == ticket.HolderUserId;
        return new SharedTicketResponse(works,
            works ? $"{sender ?? "A friend"} sent you a ticket." : "This ticket can't be claimed any more.",
            sender, ev?.Id, ev?.Title, ev?.Venue, ev?.City, ev?.StartsAtUtc, ticket.TierName, ticket.SeatLabel, isYours);
    }

    /// <summary>The friend accepts: the ticket moves to their account with a new QR code.</summary>
    public async Task<TicketResponse> ClaimSharedAsync(string token, CancellationToken ct)
    {
        var ticket = await FindSharedAsync(token, ct)
                     ?? throw new DomainException("This ticket link has been used or cancelled. Ask your friend for a new one.");
        var ev = await events.GetByIdAsync(ticket.EventId, ct) ?? throw new NotFoundException("Event", ticket.EventId);
        if (ev.Status != Domain.Events.EventStatus.Published)
            throw new DomainException("This event isn't on any more.");

        var me = await users.GetByIdAsync(currentUser.UserId, ct);
        ticket.HandOver(currentUser.UserId, me?.FullName, ev.StartsAtUtc, Now);
        await CommitAsync(ct);

        var mine = await tickets.ListForUserAsync(currentUser.UserId, ct);
        return mine.First(t => t.Id == ticket.Id);
    }

    private async Task<Ticket?> FindSharedAsync(string token, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(token) || token.Length > 64
            ? null
            : await tickets.GetByShareTokenHashAsync(Ticket.HashShareToken(token), ct);

    private async Task CommitAsync(CancellationToken ct)
    {
        try { await unitOfWork.CommitAsync(ct); }
        catch (ConcurrencyConflictException)
        {
            // Scanned at the door, listed, or claimed by someone else at the same moment.
            throw new DomainException("This ticket just changed. Refresh and try again.");
        }
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>"Save to Google Wallet" link for one of MY usable tickets.</summary>
    public async Task<WalletLinkResponse> GetGoogleWalletLinkAsync(Guid ticketId, CancellationToken ct)
    {
        if (!wallet.IsEnabled)
            throw new DomainException("Google Wallet isn't set up yet.");

        var ticket = await tickets.GetByIdAsync(ticketId, ct);
        if (ticket is null || ticket.HolderUserId != currentUser.UserId || ticket.Status is TicketStatus.Void or TicketStatus.Listed)
            throw new NotFoundException("Ticket", ticketId);
        var ev = await events.GetByIdAsync(ticket.EventId, ct) ?? throw new NotFoundException("Event", ticket.EventId);
        var holder = await users.GetByIdAsync(ticket.HolderUserId, ct);

        return new WalletLinkResponse(wallet.CreateSaveUrl(new WalletTicket(
            ticket.Id, ev.Id, ev.Title, ev.Venue, ev.City, ev.StartsAtUtc, ev.EndsAtUtc,
            ticket.TierName, ticket.SeatLabel, ticket.Code, ticket.GuestName ?? holder?.FullName ?? "")));
    }

    public Task<IReadOnlyList<TicketResponse>> ListMineAsync(CancellationToken ct) =>
        tickets.ListForUserAsync(currentUser.UserId, ct);

    /// <summary>The QR image for one of MY tickets. It encodes only the random ticket code.</summary>
    public async Task<byte[]> GetQrPngAsync(Guid ticketId, CancellationToken ct)
    {
        var ticket = await tickets.GetByIdAsync(ticketId, ct);
        if (ticket is null || ticket.HolderUserId != currentUser.UserId)
            throw new NotFoundException("Ticket", ticketId);
        // No QR for a void ticket, or one listed for resale (it can't be used while listed).
        if (ticket.Status is TicketStatus.Void or TicketStatus.Listed)
            throw new NotFoundException("Ticket", ticketId);

        return qr.CreatePng(ticket.Code);
    }
}
