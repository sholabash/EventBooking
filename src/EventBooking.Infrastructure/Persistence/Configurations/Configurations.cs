using EventBooking.Domain.Community;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Partners;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;
using EventBooking.Domain.Waitlist;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EventBooking.Infrastructure.Persistence.Configurations;

// Table definitions. Status enums are stored as TEXT ("Paid", "Held") so the database is
// readable when you open it in pgAdmin. Check constraints are a last line of defence:
// even a bug in C# can't make PostgreSQL store an oversold tier.

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("users");
        b.HasKey(u => u.Id);
        b.Property(u => u.Id).ValueGeneratedNever();
        b.Property(u => u.Email).HasMaxLength(256).IsRequired();
        b.Property(u => u.FullName).HasMaxLength(100).IsRequired();
        b.Property(u => u.PasswordHash).IsRequired();
        b.Property(u => u.Role).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(u => u.Email).IsUnique();
        b.Property(u => u.ReferralCode).HasMaxLength(User.ReferralCodeLength);
        b.HasIndex(u => u.ReferralCode).IsUnique().HasFilter("\"ReferralCode\" IS NOT NULL");
        b.HasIndex(u => u.ReferredByUserId);
        b.Property(u => u.GoogleSubject).HasMaxLength(255);
        b.HasIndex(u => u.GoogleSubject).IsUnique().HasFilter("\"GoogleSubject\" IS NOT NULL");
        b.Ignore(u => u.HasPassword);
        b.Ignore(u => u.IsSuspended);
    }
}

internal sealed class EventConfiguration : IEntityTypeConfiguration<Event>
{
    public void Configure(EntityTypeBuilder<Event> b)
    {
        b.ToTable("events");
        b.HasKey(e => e.Id);
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Title).HasMaxLength(Event.MaxTitleLength).IsRequired();
        b.Property(e => e.Description).HasMaxLength(Event.MaxDescriptionLength);
        b.Property(e => e.Venue).HasMaxLength(150).IsRequired();
        b.Property(e => e.City).HasMaxLength(80).IsRequired();
        b.Property(e => e.Currency).HasMaxLength(3).IsRequired();
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.AdmissionType).HasConversion<string>().HasMaxLength(10);
        b.Ignore(e => e.AdmissionWord);
        b.Property(e => e.SeatingMode).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Category).HasConversion<string>().HasMaxLength(20); // existing rows default to 'Other' (see migration)
        b.Property(e => e.Version).IsRowVersion(); // xmin
        b.Property(e => e.WhatToExpect).HasMaxLength(Event.MaxWhatToExpectLength).IsRequired();
        b.HasIndex(e => e.SeriesId); // community of a series
        // IsFeatured: plain boolean column (false for existing events)

        // Tiers are loaded and saved with their event (stored in the private _tiers list).
        b.HasMany(e => e.Tiers).WithOne().HasForeignKey(t => t.EventId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(e => e.Tiers).UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        b.HasOne<User>().WithMany().HasForeignKey(e => e.OrganizerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.Status, e.StartsAtUtc }); // "published, upcoming" listing
        b.HasIndex(e => e.OrganizerId);
        b.HasIndex(e => new { e.Status, e.Category, e.StartsAtUtc }); // category chips on the home page
    }
}

internal sealed class TicketTierConfiguration : IEntityTypeConfiguration<TicketTier>
{
    public void Configure(EntityTypeBuilder<TicketTier> b)
    {
        b.ToTable("ticket_tiers", t =>
        {
            t.HasCheckConstraint("ck_tiers_counts_non_negative", "\"Sold\" >= 0 AND \"Held\" >= 0");
            t.HasCheckConstraint("ck_tiers_never_oversold", "\"Sold\" + \"Held\" <= \"Capacity\"");
            t.HasCheckConstraint("ck_tiers_price_non_negative", "\"Price\" >= 0");
        });
        b.HasKey(t => t.Id);
        b.Property(t => t.Id).ValueGeneratedNever();
        b.Property(t => t.Name).HasMaxLength(40).IsRequired();
        b.Property(t => t.Price).HasPrecision(18, 2);
        b.Ignore(t => t.Available);
    }
}

internal sealed class SeatConfiguration : IEntityTypeConfiguration<Seat>
{
    public void Configure(EntityTypeBuilder<Seat> b)
    {
        b.ToTable("seats");
        b.HasKey(s => s.Id);
        b.Property(s => s.Id).ValueGeneratedNever();
        b.Property(s => s.Row).HasMaxLength(2).IsRequired();
        b.Property(s => s.Label).HasMaxLength(10).IsRequired();
        b.Property(s => s.Status).HasConversion<string>().HasMaxLength(16);

        b.HasIndex(s => new { s.EventId, s.Label }).IsUnique(); // no duplicate "C-7"
        b.HasIndex(s => s.OrderId);
        b.HasOne<Event>().WithMany().HasForeignKey(s => s.EventId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<TicketTier>().WithMany().HasForeignKey(s => s.TierId).OnDelete(DeleteBehavior.Restrict);
        // No foreign key on OrderId on purpose: a seat is held a moment BEFORE its order row is inserted.
    }
}

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> b)
    {
        b.ToTable("orders", t =>
        {
            t.HasCheckConstraint("ck_orders_total_non_negative", "\"Total\" >= 0");
            t.HasCheckConstraint("ck_orders_resale_refund_within_total", "\"ResaleRefundedAmount\" >= 0 AND \"ResaleRefundedAmount\" <= \"Total\"");
        });
        b.HasKey(o => o.Id);
        b.Property(o => o.Id).ValueGeneratedNever();
        b.Property(o => o.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(o => o.Total).HasPrecision(18, 2);
        b.Property(o => o.Currency).HasMaxLength(3).IsRequired();
        b.Property(o => o.PaymentReference).HasMaxLength(Order.MaxReferenceLength);
        b.Property(o => o.PaymentProvider).HasMaxLength(20);
        b.Property(o => o.PaymentUrl).HasMaxLength(500);
        b.Property(o => o.IdempotencyKey).HasMaxLength(100).IsRequired();
        b.Property(o => o.Version).IsRowVersion();
        b.Ignore(o => o.TicketCount);
        b.Ignore(o => o.IsFree);
        b.Ignore(o => o.IsSquadPool);
        b.Ignore(o => o.IsResale);
        b.Ignore(o => o.RefundableAmount);
        b.Property(o => o.SquadCode).HasMaxLength(Order.SquadCodeLength);
        b.Property(o => o.ResaleRefundedAmount).HasPrecision(18, 2);
        // IsComplimentary: plain boolean column (false for existing orders)
        b.HasIndex(o => o.SquadCode).HasFilter("\"SquadCode\" IS NOT NULL");
        b.HasIndex(o => o.ResaleTicketId).HasFilter("\"ResaleTicketId\" IS NOT NULL");

        b.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(o => o.Lines).UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        b.HasIndex(o => new { o.UserId, o.IdempotencyKey }).IsUnique(); // double-click safe
        b.HasIndex(o => o.PaymentReference).IsUnique().HasFilter("\"PaymentReference\" IS NOT NULL");
        b.HasIndex(o => new { o.Status, o.ExpiresAtUtc });            // the expiry job's query
        b.HasIndex(o => new { o.EventId, o.Status });

        b.HasOne<Event>().WithMany().HasForeignKey(o => o.EventId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(o => o.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderLineConfiguration : IEntityTypeConfiguration<OrderLine>
{
    public void Configure(EntityTypeBuilder<OrderLine> b)
    {
        b.ToTable("order_lines", t => t.HasCheckConstraint("ck_order_lines_quantity_positive", "\"Quantity\" > 0"));
        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();
        b.Property(l => l.TierName).HasMaxLength(40).IsRequired();
        b.Property(l => l.SeatLabel).HasMaxLength(10);
        b.Property(l => l.UnitPrice).HasPrecision(18, 2);
        b.Ignore(l => l.LineTotal);
        b.HasOne<TicketTier>().WithMany().HasForeignKey(l => l.TierId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TicketConfiguration : IEntityTypeConfiguration<Ticket>
{
    public void Configure(EntityTypeBuilder<Ticket> b)
    {
        b.ToTable("tickets");
        b.HasKey(t => t.Id);
        b.Property(t => t.Id).ValueGeneratedNever();
        b.Property(t => t.Code).HasMaxLength(30).IsRequired();
        b.Property(t => t.TierName).HasMaxLength(40).IsRequired();
        b.Property(t => t.SeatLabel).HasMaxLength(10);
        b.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(t => t.Version).IsRowVersion(); // xmin: two buyers can't reserve the same resale listing
        b.Ignore(t => t.IsAvailableForResale);

        b.HasIndex(t => t.Code).IsUnique();           // every QR code is unique
        b.HasIndex(t => new { t.EventId, t.TierId, t.Status, t.ListedAtUtc }); // "next resale listing in this tier"
        b.HasIndex(t => new { t.EventId, t.Status });  // check-in counts
        b.HasIndex(t => t.HolderUserId);
        b.HasIndex(t => t.OrderId);
        b.Property(t => t.ShareTokenHash).HasMaxLength(64);
        b.Property(t => t.GuestName).HasMaxLength(Ticket.MaxGuestNameLength);
        b.HasIndex(t => t.ShareTokenHash).IsUnique();   // find a ticket from its share link

        b.HasOne<Order>().WithMany().HasForeignKey(t => t.OrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Event>().WithMany().HasForeignKey(t => t.EventId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(t => t.HolderUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class WaitlistConfiguration : IEntityTypeConfiguration<WaitlistEntry>
{
    public void Configure(EntityTypeBuilder<WaitlistEntry> b)
    {
        b.ToTable("waitlist_entries");
        b.HasKey(w => w.Id);
        b.Property(w => w.Id).ValueGeneratedNever();
        b.Property(w => w.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(w => w.Version).IsRowVersion();
        b.Ignore(w => w.IsActive);

        // One ACTIVE place per person per tier (a partial unique index: old, finished entries don't count).
        b.HasIndex(w => new { w.UserId, w.TierId }).IsUnique()
            .HasFilter("\"Status\" IN ('Waiting', 'Offered')");
        b.HasIndex(w => new { w.TierId, w.Status, w.JoinedAtUtc }); // "who's next?"

        b.HasOne<Event>().WithMany().HasForeignKey(w => w.EventId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TicketTier>().WithMany().HasForeignKey(w => w.TierId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(w => w.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EventFollowConfiguration : IEntityTypeConfiguration<EventFollow>
{
    public void Configure(EntityTypeBuilder<EventFollow> b)
    {
        b.ToTable("event_follows");
        b.HasKey(f => f.Id);
        b.Property(f => f.Id).ValueGeneratedNever();
        b.HasIndex(f => new { f.SeriesId, f.UserId }).IsUnique(); // follow once
        b.HasIndex(f => f.UserId);
    }
}

internal sealed class ChatMessageConfiguration : IEntityTypeConfiguration<ChatMessage>
{
    public void Configure(EntityTypeBuilder<ChatMessage> b)
    {
        b.ToTable("chat_messages");
        b.HasKey(m => m.Id);
        b.Property(m => m.Id).ValueGeneratedNever();
        b.Property(m => m.Body).HasMaxLength(ChatMessage.MaxLength).IsRequired();
        b.HasIndex(m => new { m.SeriesId, m.SentAtUtc }); // newest messages of a series
        b.HasIndex(m => new { m.UserId, m.SentAtUtc });   // slow-down check
    }
}

internal sealed class EventPhotoConfiguration : IEntityTypeConfiguration<EventPhoto>
{
    public void Configure(EntityTypeBuilder<EventPhoto> b)
    {
        b.ToTable("event_photos");
        b.HasKey(p => p.Id);
        b.Property(p => p.Id).ValueGeneratedNever();
        b.Property(p => p.ContentType).HasMaxLength(20).IsRequired();
        b.Property(p => p.Data).IsRequired();
        b.HasIndex(p => new { p.EventId, p.SortOrder });
    }
}

internal sealed class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> b)
    {
        b.ToTable("api_keys");
        b.HasKey(k => k.Id);
        b.Property(k => k.Id).ValueGeneratedNever();
        b.Property(k => k.Name).HasMaxLength(60).IsRequired();
        b.Property(k => k.Prefix).HasMaxLength(ApiKey.PrefixLength).IsRequired();
        b.Property(k => k.KeyHash).HasMaxLength(64).IsRequired();
        b.Ignore(k => k.IsActive);
        b.HasIndex(k => k.KeyHash).IsUnique();
        b.HasIndex(k => k.OrganizerId);
    }
}

internal sealed class ActivityEntryConfiguration : IEntityTypeConfiguration<EventBooking.Domain.Admin.ActivityEntry>
{
    public void Configure(EntityTypeBuilder<EventBooking.Domain.Admin.ActivityEntry> b)
    {
        b.ToTable("activity");
        b.HasKey(a => a.Id);
        b.Property(a => a.Id).ValueGeneratedNever();
        b.Property(a => a.Area).HasConversion<string>().HasMaxLength(12);
        b.Property(a => a.Action).HasMaxLength(40).IsRequired();
        b.Property(a => a.Summary).HasMaxLength(EventBooking.Domain.Admin.ActivityEntry.MaxSummaryLength).IsRequired();
        b.HasIndex(a => a.AtUtc);
        b.HasIndex(a => a.EventId);
        b.HasIndex(a => a.ActorUserId);
    }
}

internal sealed class ScannerLinkConfiguration : IEntityTypeConfiguration<ScannerLink>
{
    public void Configure(EntityTypeBuilder<ScannerLink> b)
    {
        b.ToTable("scanner_links");
        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();
        b.Property(l => l.Name).HasMaxLength(40).IsRequired();
        b.Property(l => l.TokenHash).HasMaxLength(64).IsRequired();
        b.Ignore(l => l.IsActive);
        b.HasIndex(l => l.TokenHash).IsUnique();
        b.HasIndex(l => l.EventId);
    }
}

internal sealed class PasswordResetTokenConfiguration : IEntityTypeConfiguration<PasswordResetToken>
{
    public void Configure(EntityTypeBuilder<PasswordResetToken> b)
    {
        b.ToTable("password_reset_tokens");
        b.HasKey(t => t.Id);
        b.Property(t => t.Id).ValueGeneratedNever();
        b.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
        b.HasIndex(t => t.TokenHash).IsUnique();
        b.HasIndex(t => t.UserId);
    }
}

