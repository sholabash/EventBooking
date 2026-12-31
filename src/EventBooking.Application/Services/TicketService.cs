using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Tickets;

namespace EventBooking.Application.Services;

public sealed class TicketService(ITicketRepository tickets, IQrCodeGenerator qr, ICurrentUser currentUser)
{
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
