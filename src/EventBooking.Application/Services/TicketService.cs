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
    ICurrentUser currentUser)
{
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
            ticket.TierName, ticket.SeatLabel, ticket.Code, holder?.FullName ?? "")));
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
