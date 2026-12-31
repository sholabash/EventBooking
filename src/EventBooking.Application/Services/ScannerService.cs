using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Events;
using EventBooking.Domain.Tickets;

namespace EventBooking.Application.Services;

/// <summary>
/// The door team. Hosts make a scanner link per helper; helpers open it on their phone and scan
/// tickets without an account. A link works for one event only, shows just enough to let
/// someone in (ticket type, seat, first name) and can be switched off at any time.
/// </summary>
public sealed class ScannerService(
    IScannerLinkRepository links,
    IEventRepository events,
    ITicketRepository tickets,
    IUserRepository users,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider time)
{
    // ---------------- Host: manage the links ----------------

    public async Task<IReadOnlyList<ScannerLinkResponse>> ListAsync(Guid eventId, CancellationToken ct)
    {
        await GetOwnedAsync(eventId, ct);
        return (await links.ListForEventAsync(eventId, ct)).Select(ToResponse).ToList();
    }

    public async Task<ScannerLinkCreatedResponse> CreateAsync(Guid eventId, CreateScannerLinkRequest request, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        if (await links.CountActiveAsync(eventId, ct) >= ScannerLink.MaxActivePerEvent)
            throw new DomainException($"An event can have up to {ScannerLink.MaxActivePerEvent} active door links. Switch one off first.");

        var (link, token) = ScannerLink.Create(ev, request.Name, Now);
        links.Add(link);
        await unitOfWork.CommitAsync(ct);
        return new ScannerLinkCreatedResponse(ToResponse(link), token);
    }

    public async Task<ScannerLinkResponse> RevokeAsync(Guid eventId, Guid linkId, CancellationToken ct)
    {
        await GetOwnedAsync(eventId, ct);
        var link = await links.GetAsync(eventId, linkId, ct) ?? throw new NotFoundException("Door link", linkId);
        link.Revoke(Now);
        await unitOfWork.CommitAsync(ct);
        return ToResponse(link);
    }

    // ---------------- Helper's phone (no account) ----------------

    public async Task<ScannerSessionResponse> OpenAsync(string token, CancellationToken ct)
    {
        var (link, ev, problem) = await ResolveAsync(token, ct);
        return problem is not null || link is null || ev is null
            ? new ScannerSessionResponse(false, problem ?? "This door link doesn't work.", null, null, null, null, null)
            : new ScannerSessionResponse(true, "Ready to scan.", link.Name, ev.Id, ev.Title, ev.Venue, ev.StartsAtUtc);
    }

    public async Task<CheckInResponse> CheckInAsync(string token, string code, CancellationToken ct)
    {
        var (link, ev, problem) = await ResolveAsync(token, ct);
        if (problem is not null || link is null || ev is null)
            return new CheckInResponse(false, problem ?? "This door link doesn't work.", null, null, null);
        if (ev.Status != EventStatus.Published)
            return new CheckInResponse(false, "This event is not on sale.", null, null, null);

        // Recorded as checked in by the host's account; the link keeps its own count.
        var result = await AdmitAsync(ev, code, ev.OrganizerId, firstNameOnly: true, ct);
        if (result.Admitted)
            await links.RecordScanAsync(link.Id, Now, ct);
        return result;
    }

    /// <summary>
    /// The door check shared by the host's own scanner and door links: one atomic UPDATE turns a
    /// Valid ticket into CheckedIn, so a ticket can never be let in twice, even on two phones at once.
    /// </summary>
    public async Task<CheckInResponse> AdmitAsync(Event ev, string code, Guid checkedInBy, bool firstNameOnly, CancellationToken ct)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length is 0 or > 40)
            return new CheckInResponse(false, "That isn't a ticket code.", null, null, null);

        var admitted = await tickets.TryCheckInAsync(ev.Id, code, checkedInBy, Now, ct);
        var ticket = await tickets.GetByCodeAsync(ev.Id, code, ct);
        if (ticket is null)
            return new CheckInResponse(false, $"No {ev.AdmissionWord} with this code for this event.", null, null, null);

        // The name the buyer put on the ticket is meant to be read at the door, so it's shown in full.
        // Otherwise: the account holder's name (first name only for helpers' door links).
        string? holder;
        if (ticket.GuestName is not null)
            holder = ticket.GuestName;
        else
        {
            var fullName = (await users.GetByIdAsync(ticket.HolderUserId, ct))?.FullName;
            holder = firstNameOnly ? fullName?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : fullName;
        }
        var checkId = ev.RequireNamedTickets;

        if (admitted)
            return new CheckInResponse(true,
                checkId && ticket.GuestName is null ? "Admitted - but this ticket has no name on it. Ask for the buyer's ID." : "Admitted. Enjoy the event!",
                ticket.TierName, ticket.SeatLabel, holder, checkId);

        var lagos = TimeSpan.FromHours(1);
        var message = ticket.Status switch
        {
            TicketStatus.CheckedIn => $"Already used at {(ticket.CheckedInAtUtc is { } at ? at.Add(lagos).ToString("HH:mm") : "")}.",
            TicketStatus.Void => $"This {ev.AdmissionWord} was refunded, resold or cancelled.",
            TicketStatus.Listed => $"This {ev.AdmissionWord} is listed for resale - the holder must unlist it first.",
            _ => "Ticket could not be checked in. Please try again."
        };
        return new CheckInResponse(false, message, ticket.TierName, ticket.SeatLabel, holder, checkId);
    }

    // ---------------- Helpers ----------------

    private async Task<(ScannerLink? Link, Event? Event, string? Problem)> ResolveAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 64)
            return (null, null, "This door link doesn't work.");
        var link = await links.GetByTokenHashAsync(ScannerLink.Hash(token), ct);
        if (link is null)
            return (null, null, "This door link doesn't work. Ask the host for a new one.");
        if (!link.IsActive)
            return (link, null, "The host has switched this door link off.");
        var ev = await events.GetByIdAsync(link.EventId, ct);
        if (ev is null || !link.WorksFor(ev, Now))
            return (link, ev, ev?.Status == EventStatus.Cancelled ? "This event was cancelled." : "This event is over, so the door link has stopped working.");
        return (link, ev, null);
    }

    private async Task<Event> GetOwnedAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct);
        if (ev is null || (ev.OrganizerId != currentUser.UserId && !currentUser.IsAdmin))
            throw new NotFoundException("Event", eventId);
        return ev;
    }

    private static ScannerLinkResponse ToResponse(ScannerLink l) =>
        new(l.Id, l.Name, l.IsActive, l.ScanCount, l.LastScanAtUtc, l.CreatedAtUtc);

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
