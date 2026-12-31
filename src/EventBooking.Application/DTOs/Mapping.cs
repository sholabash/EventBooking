using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;

namespace EventBooking.Application.DTOs;

/// <summary>Domain objects -> response DTOs.</summary>
internal static class Mapping
{
    public static TierResponse ToResponse(this TicketTier t) =>
        new(t.Id, t.Name, t.Price, t.Capacity, Math.Max(0, t.Available), t.Available <= 0);

    public static EventResponse ToResponse(this Event e, DateTime nowUtc) =>
        new(e.Id, e.OrganizerId, e.Title, e.Description, e.Venue, e.City, e.StartsAtUtc, e.EndsAtUtc,
            e.SeatingMode.ToString(), e.Status.ToString(), e.Currency, e.IsOnSale(nowUtc),
            e.Tiers.OrderBy(t => t.SortOrder).Select(t => t.ToResponse()).ToList(), e.Category.ToString(),
            e.WhatToExpect, e.SeriesId, e.PreviousEditionId, RequireNamedTickets: e.RequireNamedTickets,
            AdmissionType: e.AdmissionType.ToString(), IsPrivate: e.IsPrivate);

    public static SeatResponse ToResponse(this Seat s) =>
        new(s.Id, s.TierId, s.Row, s.Number, s.Label, s.Status.ToString());

    public static OrderResponse ToResponse(this Order o, Event ev, DateTime nowUtc) =>
        new(o.Id, o.EventId, ev.Title, o.Status.ToString(), o.Total, o.Currency, o.CreatedAtUtc, o.ExpiresAtUtc,
            o.PaidAtUtc, o.PaymentReference, o.WaitlistEntryId is not null,
            o.CanBeRefundedByAttendee(ev.StartsAtUtc, nowUtc) && ev.Status == EventStatus.Published,
            o.Lines.Select(l => new OrderLineResponse(l.TierId, l.TierName, l.SeatLabel, l.UnitPrice, l.Quantity)).ToList(),
            o.SquadCode, o.IsSquadPool, o.IsResale);
}
