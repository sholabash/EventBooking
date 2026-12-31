using System.Net;
using System.Net.Http.Json;
using EventBooking.Application.DTOs;
using EventBooking.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using static EventBooking.IntegrationTests.TestClient;

namespace EventBooking.IntegrationTests;

public sealed class BookingApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task EveryUser_CanHostEvents_ButVisitorsMustSignIn()
    {
        var attendee = await RegisterAsync(factory); // signed up as "Attendee"
        Assert.Equal(HttpStatusCode.OK, (await attendee.GetAsync("/api/organizer/events")).StatusCode);

        var ev = await CreateTieredEventAsync(attendee, ("Regular", 1_000m, 10));
        Assert.Equal("Published", ev.Status);

        var visitor = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/organizer/events")).StatusCode);
    }

    [Fact]
    public async Task ForgotPassword_AnswersTheSame_ForUnknownEmails_AndBadTokensAreRejected()
    {
        var client = factory.CreateClient();
        var unknown = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "nobody-here@example.com" });
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);

        var reset = await client.PostAsJsonAsync("/api/auth/reset-password", new { token = "not-a-real-token", password = "NewPassword123!" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reset.StatusCode);
    }

    [Fact]
    public async Task BuyTickets_PayWithSimulatedCheckout_GetTicketsWithQrCodes()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Regular", 5_000m, 50), ("VIP", 20_000m, 5));
        var vip = ev.Tiers.Single(t => t.Name == "VIP");
        var buyer = await RegisterAsync(factory);

        var order = await ReadAsync<OrderResponse>(await OrderTiersAsync(buyer, ev.Id, vip.Id, 2));
        Assert.Equal("Pending", order.Status);
        Assert.Equal(40_000m, order.Total);

        var result = await PayAsync(buyer, order.Id);
        Assert.True(result.Paid, result.Message);

        var tickets = await ReadAsync<List<TicketResponse>>(await buyer.GetAsync("/api/tickets"));
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal("Valid", t.Status));

        var qr = await buyer.GetAsync($"/api/tickets/{tickets[0].Id}/qr");
        Assert.Equal("image/png", qr.Content.Headers.ContentType?.MediaType);

        var dashboard = await ReadAsync<EventDashboardResponse>(await organizer.GetAsync($"/api/organizer/events/{ev.Id}/dashboard"));
        Assert.Equal(2, dashboard.TicketsSold);
        Assert.Equal(40_000m, dashboard.Revenue);
    }

    [Fact]
    public async Task DeclinedPayment_IssuesNoTickets()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Regular", 5_000m, 10));
        var buyer = await RegisterAsync(factory);
        var order = await ReadAsync<OrderResponse>(await OrderTiersAsync(buyer, ev.Id, ev.Tiers[0].Id, 1));

        var result = await PayAsync(buyer, order.Id, succeed: false);

        Assert.False(result.Paid);
        Assert.Empty(await ReadAsync<List<TicketResponse>>(await buyer.GetAsync("/api/tickets")));
    }

    /// <summary>THE test: 20 people race for 5 tickets at the same moment. Exactly 5 must win.</summary>
    [Fact]
    public async Task TwentyBuyersRacingForFiveTickets_ExactlyFiveWin()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Last chance", 1_000m, 5));
        var buyers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => RegisterAsync(factory)));

        var responses = await Task.WhenAll(buyers.Select(b => OrderTiersAsync(b, ev.Id, ev.Tiers[0].Id, 1)));

        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(15, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var after = await ReadAsync<EventResponse>(await organizer.GetAsync($"/api/events/{ev.Id}"));
        Assert.Equal(0, after.Tiers[0].Available);
        Assert.True(after.Tiers[0].SoldOut);
    }

    [Fact]
    public async Task SameIdempotencyKeyTwice_HoldsTicketsOnce()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Regular", 1_000m, 10));
        var buyer = await RegisterAsync(factory);

        var first = await ReadAsync<OrderResponse>(await OrderTiersAsync(buyer, ev.Id, ev.Tiers[0].Id, 3, "same-key"));
        var second = await ReadAsync<OrderResponse>(await OrderTiersAsync(buyer, ev.Id, ev.Tiers[0].Id, 3, "same-key"));

        Assert.Equal(first.Id, second.Id);
        var after = await ReadAsync<EventResponse>(await buyer.GetAsync($"/api/events/{ev.Id}"));
        Assert.Equal(7, after.Tiers[0].Available);
    }

    [Fact]
    public async Task SeatMap_TwoPeopleCantHoldTheSameSeat()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var draft = await CreateDraftAsync(organizer, "Reserved");
        var withTier = await ReadAsync<EventResponse>(await organizer.PostAsJsonAsync($"/api/organizer/events/{draft.Id}/tiers",
            new { name = "Stalls", price = 8_000m, capacity = 0 }));
        var map = await ReadAsync<SeatMapResponse>(await organizer.PostAsJsonAsync($"/api/organizer/events/{draft.Id}/seat-sections",
            new { tierId = withTier.Tiers[0].Id, fromRow = "A", toRow = "B", seatsPerRow = 5 }));
        Assert.Equal(10, map.Seats.Count);
        await ReadAsync<EventResponse>(await organizer.PostAsync($"/api/organizer/events/{draft.Id}/publish", null));

        var a1 = map.Seats.Single(s => s.Label == "A-1").Id;
        var a2 = map.Seats.Single(s => s.Label == "A-2").Id;
        var alice = await RegisterAsync(factory);
        var bob = await RegisterAsync(factory);

        Assert.Equal(HttpStatusCode.Created, (await OrderSeatsAsync(alice, draft.Id, a1, a2)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await OrderSeatsAsync(bob, draft.Id, a2)).StatusCode);

        var seats = await ReadAsync<SeatMapResponse>(await bob.GetAsync($"/api/events/{draft.Id}/seats"));
        Assert.Equal("Held", seats.Seats.Single(s => s.Id == a2).Status);
        Assert.Equal("Available", seats.Seats.Single(s => s.Label == "A-3").Status);
    }

    [Fact]
    public async Task CheckIn_AdmitsOnce_ThenSaysAlreadyUsed()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Regular", 2_000m, 10));
        var buyer = await RegisterAsync(factory);
        var order = await ReadAsync<OrderResponse>(await OrderTiersAsync(buyer, ev.Id, ev.Tiers[0].Id, 1));
        await PayAsync(buyer, order.Id);
        var code = (await ReadAsync<List<TicketResponse>>(await buyer.GetAsync("/api/tickets")))[0].Code;

        var first = await ReadAsync<CheckInResponse>(await organizer.PostAsJsonAsync($"/api/organizer/events/{ev.Id}/check-in", new { code }));
        var second = await ReadAsync<CheckInResponse>(await organizer.PostAsJsonAsync($"/api/organizer/events/{ev.Id}/check-in", new { code }));
        var fake = await ReadAsync<CheckInResponse>(await organizer.PostAsJsonAsync($"/api/organizer/events/{ev.Id}/check-in", new { code = "EVT-0000-0000-0000-0000" }));

        Assert.True(first.Admitted);
        Assert.False(second.Admitted);
        Assert.Contains("Already used", second.Message);
        Assert.False(fake.Admitted);
    }

    [Fact]
    public async Task UnpaidHold_ExpiresAndTheTicketsComeBack()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Regular", 1_000m, 2));
        var buyer = await RegisterAsync(factory);
        var order = await ReadAsync<OrderResponse>(await OrderTiersAsync(buyer, ev.Id, ev.Tiers[0].Id, 2));

        await RunExpiryJobAsync(DateTime.UtcNow.AddMinutes(11));

        var expired = await ReadAsync<OrderResponse>(await buyer.GetAsync($"/api/orders/{order.Id}"));
        Assert.Equal("Expired", expired.Status);
        var after = await ReadAsync<EventResponse>(await buyer.GetAsync($"/api/events/{ev.Id}"));
        Assert.Equal(2, after.Tiers[0].Available);
    }

    [Fact]
    public async Task Refund_GivesTheTicketToTheWaitlist_WhoCanThenPay()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Only one", 3_000m, 1));
        var tierId = ev.Tiers[0].Id;

        var first = await RegisterAsync(factory);
        var firstOrder = await ReadAsync<OrderResponse>(await OrderTiersAsync(first, ev.Id, tierId, 1));
        await PayAsync(first, firstOrder.Id);

        // Sold out: the next person can't buy, so they join the waitlist.
        var second = await RegisterAsync(factory);
        Assert.Equal(HttpStatusCode.Conflict, (await OrderTiersAsync(second, ev.Id, tierId, 1)).StatusCode);
        var entry = await ReadAsync<WaitlistEntryResponse>(await second.PostAsJsonAsync($"/api/events/{ev.Id}/waitlist", new { tierId, quantity = 1 }));
        Assert.Equal(1, entry.Position);

        // The first buyer refunds: their ticket is voided and OFFERED to the waitlist (not put on public sale).
        var refunded = await ReadAsync<OrderResponse>(await first.PostAsync($"/api/orders/{firstOrder.Id}/refund", null));
        Assert.Equal("Refunded", refunded.Status);
        Assert.Equal("Void", (await ReadAsync<List<TicketResponse>>(await first.GetAsync("/api/tickets")))[0].Status);

        var stranger = await RegisterAsync(factory);
        Assert.Equal(HttpStatusCode.Conflict, (await OrderTiersAsync(stranger, ev.Id, tierId, 1)).StatusCode);

        var offered = Assert.Single(await ReadAsync<List<WaitlistEntryResponse>>(await second.GetAsync("/api/waitlist")));
        Assert.Equal("Offered", offered.Status);
        Assert.NotNull(offered.OfferOrderId);

        var paid = await PayAsync(second, offered.OfferOrderId!.Value);
        Assert.True(paid.Paid, paid.Message);
        Assert.Equal("Converted", (await ReadAsync<List<WaitlistEntryResponse>>(await second.GetAsync("/api/waitlist")))[0].Status);
    }

    [Fact]
    public async Task CancellingTheEvent_RefundsEveryone()
    {
        var organizer = await RegisterAsync(factory, "Organizer");
        var ev = await CreateTieredEventAsync(organizer, ("Regular", 2_500m, 10));
        var buyer = await RegisterAsync(factory);
        var order = await ReadAsync<OrderResponse>(await OrderTiersAsync(buyer, ev.Id, ev.Tiers[0].Id, 2));
        await PayAsync(buyer, order.Id);

        var cancel = await organizer.PostAsync($"/api/organizer/events/{ev.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        Assert.Equal("Refunded", (await ReadAsync<OrderResponse>(await buyer.GetAsync($"/api/orders/{order.Id}"))).Status);
        Assert.All(await ReadAsync<List<TicketResponse>>(await buyer.GetAsync("/api/tickets")), t => Assert.Equal("Void", t.Status));
    }

    private async Task RunExpiryJobAsync(DateTime now)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderService>().ExpireDueAsync(now, CancellationToken.None);
    }
}
