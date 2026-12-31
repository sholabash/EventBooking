using EventBooking.Application.Abstractions;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;

namespace EventBooking.Api.Demo;

/// <summary>
/// Makes the hosted site worth clicking for a recruiter who has 2 minutes:
///   - two demo accounts (organizer + attendee) with a password from configuration,
///   - three upcoming Lagos events (tiers, a seat map, a free one),
///   - the attendee already owns tickets, so "My tickets" shows QR codes straight away.
/// Runs at start-up when Demo:Enabled is true. Safe to run every time: it only adds what's
/// missing, and when the sample events are in the past it creates fresh ones.
/// </summary>
public static class DemoDataSeeder
{
    public const string OrganizerEmail = "demo.organizer@bashevent.app";
    public const string AttendeeEmail = "demo.fan@bashevent.app";

    public static async Task SeedAsync(IServiceProvider root, IConfiguration configuration, ILogger logger)
    {
        var password = configuration["Demo:Password"];
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            logger.LogWarning("Demo:Enabled is true but Demo:Password is missing or shorter than 8 characters - no demo data created.");
            return;
        }

        await using var scope = root.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<IUserRepository>();
        var events = sp.GetRequiredService<IEventRepository>();
        var unitOfWork = sp.GetRequiredService<IUnitOfWork>();
        var hasher = sp.GetRequiredService<IPasswordHasher>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        // ---- 1. Accounts ----
        var organizer = await EnsureUserAsync(OrganizerEmail, "Ada Demo-Organizer", UserRole.Organizer);
        var attendee = await EnsureUserAsync(AttendeeEmail, "Bola Demo-Fan", UserRole.Attendee);
        await unitOfWork.CommitAsync(CancellationToken.None);

        // ---- 2. Events: only if the demo organizer has nothing coming up ----
        var upcoming = (await events.GetByOrganizerAsync(organizer.Id, CancellationToken.None))
            .Any(e => e.Status == nameof(EventStatus.Published) && e.StartsAtUtc > now.AddDays(2));
        if (upcoming)
        {
            logger.LogInformation("Demo data already present.");
            return;
        }

        // Lagos is UTC+1: 18:00 UTC = 7 PM in Lagos.
        var day = now.Date;

        var concert = Event.Create(organizer.Id, "Afrobeats Night Live",
            "A night of live Afrobeats with a full band, special guests and the best sound in Lagos.\nDoors open 6 PM. Dress code: owambe chic.",
            "Eko Convention Center, Victoria Island", "Lagos", day.AddDays(21).AddHours(18), day.AddDays(21).AddHours(23), SeatingMode.Tiered, now);
        concert.SetCategory(EventCategory.Music);
        concert.AddTier("Regular", 15_000m, 200);
        var vip = concert.AddTier("VIP", 50_000m, 30);
        concert.AddTier("VVIP Table", 150_000m, 5);
        concert.Publish(now);

        var summit = Event.Create(organizer.Id, "Lagos Tech Summit 2027",
            "Talks on .NET, cloud and fintech from engineers building Africa's biggest platforms. Pick your seat - front rows sell out first.",
            "Landmark Centre, Oniru", "Lagos", day.AddDays(35).AddHours(8), day.AddDays(35).AddHours(16), SeatingMode.Reserved, now);
        summit.SetCategory(EventCategory.Tech);
        var front = summit.AddTier("Front rows", 40_000m, 0);
        var standard = summit.AddTier("Standard", 20_000m, 0);
        var frontSeats = Seat.CreateSection(summit, front.Id, 'A', 'B', 12, new HashSet<string>());
        var standardSeats = Seat.CreateSection(summit, standard.Id, 'C', 'F', 12, frontSeats.Select(s => s.Label).ToHashSet());
        summit.Publish(now);

        var openMic = Event.Create(organizer.Id, "Freedom Park Open Mic",
            "Poetry, comedy and acoustic sets under the stars. Free entry - grab a ticket so we know you're coming.",
            "Freedom Park, Lagos Island", "Lagos", day.AddDays(10).AddHours(17), day.AddDays(10).AddHours(21), SeatingMode.Tiered, now);
        openMic.SetCategory(EventCategory.Comedy);
        openMic.AddTier("Free entry", 0m, 100);
        openMic.Publish(now);

        events.Add(concert);
        events.Add(summit);
        events.Add(openMic);
        events.AddSeats(frontSeats.Concat(standardSeats));
        await unitOfWork.CommitAsync(CancellationToken.None);

        // ---- 3. The demo attendee already owns tickets ----
        var inventory = sp.GetRequiredService<IInventory>();
        var orders = sp.GetRequiredService<IOrderRepository>();
        var tickets = sp.GetRequiredService<ITicketRepository>();

        await unitOfWork.InTransactionAsync(async () =>
        {
            // 2 x VIP at the concert (same atomic inventory steps as a real purchase).
            var vipOrder = Order.ForTiers(concert, attendee.Id, new Dictionary<Guid, int> { [vip.Id] = 2 },
                $"demo-{Guid.NewGuid():N}", now.AddMinutes(10), now);
            await inventory.TryHoldTierAsync(vip.Id, 2, CancellationToken.None);
            await inventory.ConfirmTierHoldAsync(vip.Id, 2, CancellationToken.None);
            vipOrder.MarkPaid(now);
            orders.Add(vipOrder);
            tickets.AddRange(IssueTickets(vipOrder, now));

            // Seats C-5 and C-6 at the summit.
            var chosen = standardSeats.Where(s => s.Label is "C-5" or "C-6").ToList();
            var seatOrder = Order.ForSeats(summit, attendee.Id, chosen, $"demo-{Guid.NewGuid():N}", now.AddMinutes(10), now);
            await inventory.HoldSeatsAsync(chosen.Select(s => s.Id).ToList(), seatOrder.Id, CancellationToken.None);
            await inventory.ConfirmSeatsAsync(seatOrder.Id, CancellationToken.None);
            await inventory.TryHoldTierAsync(standard.Id, 2, CancellationToken.None);
            await inventory.ConfirmTierHoldAsync(standard.Id, 2, CancellationToken.None);
            seatOrder.MarkPaid(now);
            orders.Add(seatOrder);
            tickets.AddRange(IssueTickets(seatOrder, now));
            return true;
        }, CancellationToken.None);

        logger.LogInformation("Demo data created: 2 accounts, 3 events, 4 tickets.");

        async Task<User> EnsureUserAsync(string email, string name, UserRole role)
        {
            var existing = await users.GetByEmailAsync(email, CancellationToken.None);
            if (existing is not null) return existing;

            var user = User.Register(email, name, hasher.Hash(password), role, now);
            users.Add(user);
            return user;
        }
    }

    private static IEnumerable<Ticket> IssueTickets(Order order, DateTime now) =>
        order.Lines.SelectMany(line => Enumerable.Range(0, line.Quantity).Select(_ =>
            Ticket.Issue(order.Id, order.EventId, line.TierId, line.TierName, line.SeatLabel, order.UserId, now)));
}
