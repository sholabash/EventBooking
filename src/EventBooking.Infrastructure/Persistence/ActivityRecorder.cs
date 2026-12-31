using System.Globalization;
using EventBooking.Application.Abstractions;
using EventBooking.Domain.Admin;
using EventBooking.Domain.Community;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Partners;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;
using EventBooking.Domain.Waitlist;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EventBooking.Infrastructure.Persistence;

/// <summary>
/// Writes the admins' activity feed. Just before changes are saved it looks at what is being
/// added, changed or deleted (accounts, events, tiers, orders, tickets, door links, photos, keys,
/// chat) and adds a plain-language line for each, in the same save. Because it watches the saves
/// themselves, every screen and every future feature is covered without extra code.
/// Counters changed straight in SQL (stock, check-ins) are not tracked here on purpose: they'd
/// flood the feed, and the dashboards already show them.
/// </summary>
internal sealed class ActivityRecorder(ICurrentUser currentUser, TimeProvider time) : SaveChangesInterceptor
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");
    private static readonly TimeSpan Lagos = TimeSpan.FromHours(1);

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Record(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Record(DbContext? context)
    {
        if (context is not AppDbContext db) return;

        var now = time.GetUtcNow().UtcDateTime;
        var actor = currentUser.OptionalUserId;
        var lines = new List<ActivityEntry>();

        void Add(ActivityArea area, string action, string summary, Guid? eventId = null, bool important = false, Guid? who = null) =>
            lines.Add(ActivityEntry.Create(area, action, summary, actor ?? who, eventId, important, now));

        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList())
        {
            switch (entry.Entity)
            {
                case User u: Users(entry, u, Add); break;
                case Event ev: Events(entry, ev, Add); break;
                case TicketTier t: Tiers(entry, t, Add); break;
                case Order o: Orders(entry, o, Add); break;
                case Ticket t: Tickets(entry, t, Add); break;
                case ScannerLink l:
                    if (entry.State == EntityState.Added) Add(ActivityArea.Door, "door.created", $"Door link created: {l.Name}", l.EventId);
                    else if (Changed(entry, nameof(ScannerLink.RevokedAtUtc)) && l.RevokedAtUtc is not null)
                        Add(ActivityArea.Door, "door.revoked", $"Door link switched off: {l.Name}", l.EventId);
                    break;
                case EventPhoto p:
                    if (entry.State == EntityState.Added) Add(ActivityArea.Event, "photo.added", "Photo added", p.EventId);
                    else if (entry.State == EntityState.Deleted) Add(ActivityArea.Event, "photo.removed", "Photo removed", p.EventId);
                    break;
                case ApiKey k:
                    if (entry.State == EntityState.Added) Add(ActivityArea.Account, "apikey.created", $"Partner API key created: {k.Name}", who: k.OrganizerId);
                    else if (Changed(entry, nameof(ApiKey.RevokedAtUtc)) && k.RevokedAtUtc is not null)
                        Add(ActivityArea.Account, "apikey.revoked", $"Partner API key revoked: {k.Name}", who: k.OrganizerId);
                    break;
                case ChatMessage m when Changed(entry, nameof(ChatMessage.DeletedAtUtc)) && m.DeletedAtUtc is not null:
                    Add(ActivityArea.Moderation, "chat.deleted", $"Chat message removed: \"{Short(m.Body, 80)}\"", null);
                    break;
                case WaitlistEntry w when entry.State == EntityState.Added:
                    Add(ActivityArea.Ticket, "waitlist.joined", $"Joined the waitlist for {w.Quantity}", w.EventId, who: w.UserId);
                    break;
                case PasswordResetToken r when entry.State == EntityState.Added:
                    Add(ActivityArea.Account, "password.reset-requested", "Password reset requested", who: r.UserId);
                    break;
            }
        }

        if (lines.Count > 0)
            db.ActivityEntries.AddRange(lines);
    }

    private delegate void Adder(ActivityArea area, string action, string summary, Guid? eventId = null, bool important = false, Guid? who = null);

    private static void Users(EntityEntry entry, User u, Adder add)
    {
        var who = $"{u.FullName} ({u.Email})";
        if (entry.State == EntityState.Added)
        {
            add(ActivityArea.Account, "account.created", $"New account: {who}{(u.GoogleSubject is null ? "" : " with Google")}", who: u.Id);
            return;
        }
        if (Changed(entry, nameof(User.Role)))
            add(ActivityArea.Account, "account.role", u.Role == UserRole.Admin ? $"Admin access given to {who}" : $"Admin access removed from {who}", important: true, who: u.Id);
        if (Changed(entry, nameof(User.SuspendedAtUtc)))
            add(ActivityArea.Account, "account.suspended", u.SuspendedAtUtc is null ? $"Account restored: {who}" : $"Account suspended: {who}", important: true, who: u.Id);
        if (Changed(entry, nameof(User.PasswordHash)))
            add(ActivityArea.Account, "account.password", $"Password changed: {who}", who: u.Id);
        if (Changed(entry, nameof(User.GoogleSubject)) && u.GoogleSubject is not null)
            add(ActivityArea.Account, "account.google", $"Google sign-in linked: {who}", who: u.Id);
        if (Changed(entry, nameof(User.FullName)))
            add(ActivityArea.Account, "account.name", $"Name changed: {Original<string>(entry, nameof(User.FullName))} → {u.FullName}", who: u.Id);
    }

    private static readonly (string Property, string Label)[] EventFields =
    [
        (nameof(Event.Title), "title"), (nameof(Event.Description), "description"), (nameof(Event.WhatToExpect), "what to expect"),
        (nameof(Event.Category), "category"), (nameof(Event.RequireNamedTickets), "named tickets"), (nameof(Event.IsPrivate), "private"),
        (nameof(Event.AdmissionType), "tickets/passes/invites"), (nameof(Event.SeatingMode), "seating")
    ];

    private static void Events(EntityEntry entry, Event ev, Adder add)
    {
        if (entry.State == EntityState.Added)
        {
            add(ActivityArea.Event, "event.created", $"Event created: {ev.Title} ({When(ev.StartsAtUtc)}, {ev.Venue}, {ev.City})", ev.Id, who: ev.OrganizerId);
            return;
        }
        if (entry.State != EntityState.Modified) return;

        if (Changed(entry, nameof(Event.Status)))
        {
            if (ev.Status == EventStatus.Published) add(ActivityArea.Event, "event.published", $"Event published: {ev.Title}", ev.Id, who: ev.OrganizerId);
            if (ev.Status == EventStatus.Cancelled) add(ActivityArea.Event, "event.cancelled", $"Event cancelled: {ev.Title}. Paid orders are being refunded", ev.Id, important: true, who: ev.OrganizerId);
        }

        var moved = new List<string>();
        if (Changed(entry, nameof(Event.StartsAtUtc)))
            moved.Add($"{When(Original<DateTime>(entry, nameof(Event.StartsAtUtc)))} → {When(ev.StartsAtUtc)}");
        else if (Changed(entry, nameof(Event.EndsAtUtc)))
            moved.Add($"ends {When(ev.EndsAtUtc)}");
        if (Changed(entry, nameof(Event.Venue)) || Changed(entry, nameof(Event.City)))
            moved.Add($"{Original<string>(entry, nameof(Event.Venue))}, {Original<string>(entry, nameof(Event.City))} → {ev.Venue}, {ev.City}");
        if (moved.Count > 0)
            add(ActivityArea.Event, "event.moved", $"Date/place changed for {ev.Title}: {string.Join("; ", moved)}",
                ev.Id, important: ev.Status == EventStatus.Published, who: ev.OrganizerId);

        if (Changed(entry, nameof(Event.IsFeatured)))
            add(ActivityArea.Event, "event.featured", ev.IsFeatured ? $"Featured on the home page: {ev.Title}" : $"Removed from featured: {ev.Title}", ev.Id);

        var edited = EventFields.Where(f => Changed(entry, f.Property)).Select(f => f.Label).ToList();
        if (edited.Count > 0)
            add(ActivityArea.Event, "event.edited", $"Event edited: {ev.Title} (changed {string.Join(", ", edited)})", ev.Id, who: ev.OrganizerId);
    }

    private static void Tiers(EntityEntry entry, TicketTier t, Adder add)
    {
        switch (entry.State)
        {
            case EntityState.Added:
                add(ActivityArea.Event, "tier.added", $"Tier added: {t.Name}, {Naira(t.Price)}{(t.Capacity > 0 ? $" × {t.Capacity:N0}" : "")}", t.EventId);
                break;
            case EntityState.Deleted:
                add(ActivityArea.Event, "tier.removed", $"Tier removed: {t.Name}", t.EventId);
                break;
            case EntityState.Modified:
                if (Changed(entry, nameof(TicketTier.Name)))
                    add(ActivityArea.Event, "tier.renamed", $"Tier renamed: {Original<string>(entry, nameof(TicketTier.Name))} → {t.Name}", t.EventId);
                if (Changed(entry, nameof(TicketTier.Capacity)))
                    add(ActivityArea.Event, "tier.size", $"{t.Name}: {Original<int>(entry, nameof(TicketTier.Capacity)):N0} → {t.Capacity:N0} places", t.EventId);
                if (Changed(entry, nameof(TicketTier.Price)))
                    add(ActivityArea.Event, "tier.price", $"{t.Name}: price {Naira(Original<decimal>(entry, nameof(TicketTier.Price)))} → {Naira(t.Price)}", t.EventId, important: true);
                break;
        }
    }

    private static void Orders(EntityEntry entry, Order o, Adder add)
    {
        var count = o.Lines.Sum(l => l.Quantity);
        var what = string.Join(", ", o.Lines.GroupBy(l => l.TierName).Select(g => $"{g.Sum(l => l.Quantity)} × {g.Key}"));

        if (entry.State == EntityState.Added)
        {
            if (o.IsComplimentary)
                add(ActivityArea.Ticket, "order.comp", $"Free (comp) tickets given: {what}", o.EventId, who: o.UserId);
            return; // ordinary checkouts are logged when they're paid, not when started
        }
        if (entry.State != EntityState.Modified) return;

        if (Changed(entry, nameof(Order.Status)))
        {
            if (o.Status == OrderStatus.Paid)
                add(ActivityArea.Money, "order.paid",
                    $"{(o.IsResale ? "Resale purchase" : o.SquadPoolOrderId is not null ? "Squad share paid" : "Payment")}: {Naira(o.Total)} for {what}",
                    o.EventId, who: o.UserId);
            else if (o.Status == OrderStatus.Refunded)
                add(ActivityArea.Money, "order.refunded", $"Refund: {Naira(o.Total)} for {count} ticket(s)", o.EventId, important: true, who: o.UserId);
        }
        if (Changed(entry, nameof(Order.SquadCode)) && o.SquadCode is not null)
            add(ActivityArea.Ticket, "squad.started", $"Squad started for {what} (code {o.SquadCode})", o.EventId, who: o.UserId);
        if (Changed(entry, nameof(Order.ResaleRefundedAmount)))
            add(ActivityArea.Money, "resale.payout", $"Resale payout to seller: {Naira(o.ResaleRefundedAmount)} so far", o.EventId, who: o.UserId);
    }

    private static void Tickets(EntityEntry entry, Ticket t, Adder add)
    {
        if (entry.State != EntityState.Modified) return; // new tickets are covered by the payment line

        if (Changed(entry, nameof(Ticket.HolderUserId)))
            add(ActivityArea.Ticket, "ticket.handed-over", $"{t.TierName} ticket sent to a friend (new QR code issued)", t.EventId, who: t.HolderUserId);
        if (Changed(entry, nameof(Ticket.Status)))
        {
            var before = Original<TicketStatus>(entry, nameof(Ticket.Status));
            if (t.Status == TicketStatus.Listed) add(ActivityArea.Ticket, "resale.listed", $"{t.TierName} ticket listed for resale", t.EventId, who: t.HolderUserId);
            else if (before == TicketStatus.Listed && t.Status == TicketStatus.Valid) add(ActivityArea.Ticket, "resale.unlisted", $"{t.TierName} resale listing removed", t.EventId, who: t.HolderUserId);
            else if (t.Status == TicketStatus.Void && t.ResoldAtUtc is not null) add(ActivityArea.Ticket, "resale.sold", $"{t.TierName} ticket resold at face value", t.EventId);
        }
        if (Changed(entry, nameof(Ticket.GuestName)) && !Changed(entry, nameof(Ticket.HolderUserId)))
            add(ActivityArea.Ticket, "ticket.named", $"Name on {t.TierName} ticket: {Original<string?>(entry, nameof(Ticket.GuestName)) ?? "(none)"} → {t.GuestName ?? "(none)"}", t.EventId, who: t.HolderUserId);
        if (Changed(entry, nameof(Ticket.ShareTokenHash)) && t.ShareTokenHash is not null)
            add(ActivityArea.Ticket, "ticket.share-link", $"Send-to-a-friend link made for a {t.TierName} ticket", t.EventId, who: t.HolderUserId);
    }

    // ---------------- Helpers ----------------

    private static bool Changed(EntityEntry entry, string property)
    {
        if (entry.State != EntityState.Modified) return false;
        var p = entry.Property(property);
        return p.IsModified && !Equals(p.OriginalValue, p.CurrentValue);
    }

    private static T Original<T>(EntityEntry entry, string property) => (T)entry.Property(property).OriginalValue!;

    private static string When(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(Lagos).ToString("ddd d MMM yyyy, h:mm tt", En);

    private static string Naira(decimal amount) => amount == 0 ? "free" : "₦" + amount.ToString("N0", CultureInfo.InvariantCulture);

    private static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
