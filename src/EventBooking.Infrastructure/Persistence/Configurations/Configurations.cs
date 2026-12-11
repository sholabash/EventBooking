using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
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
        b.Property(e => e.SeatingMode).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Version).IsRowVersion(); // xmin

        // Tiers are loaded and saved with their event (stored in the private _tiers list).
        b.HasMany(e => e.Tiers).WithOne().HasForeignKey(t => t.EventId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(e => e.Tiers).UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        b.HasOne<User>().WithMany().HasForeignKey(e => e.OrganizerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.Status, e.StartsAtUtc }); // "published, upcoming" listing
        b.HasIndex(e => e.OrganizerId);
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
        b.ToTable("orders", t => t.HasCheckConstraint("ck_orders_total_non_negative", "\"Total\" >= 0"));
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

        b.HasIndex(t => t.Code).IsUnique();           // every QR code is unique
        b.HasIndex(t => new { t.EventId, t.Status });  // check-in counts
        b.HasIndex(t => t.HolderUserId);
        b.HasIndex(t => t.OrderId);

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
