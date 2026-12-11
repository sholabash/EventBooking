using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EventBooking.Application.DTOs;

namespace EventBooking.IntegrationTests;

/// <summary>Small helpers so each test reads like a story.</summary>
internal static class TestClient
{
    public const string Password = "CorrectHorse123!";
    public const string Callback = "https://localhost:7290/payment/callback";

    public static async Task<HttpClient> RegisterAsync(ApiFactory factory, string role = "Attendee")
    {
        var client = factory.CreateClient();
        var auth = await ReadAsync<AuthResponse>(await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = $"user-{Guid.NewGuid():N}@example.com", fullName = "Test Person", password = Password, role
        }));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    /// <summary>Organizer creates a published Tiered event with the given tiers.</summary>
    public static async Task<EventResponse> CreateTieredEventAsync(HttpClient organizer, params (string Name, decimal Price, int Capacity)[] tiers)
    {
        var ev = await CreateDraftAsync(organizer, "Tiered");
        foreach (var t in tiers)
            ev = await ReadAsync<EventResponse>(await organizer.PostAsJsonAsync($"/api/organizer/events/{ev.Id}/tiers",
                new { name = t.Name, price = t.Price, capacity = t.Capacity }));
        return await ReadAsync<EventResponse>(await organizer.PostAsync($"/api/organizer/events/{ev.Id}/publish", null));
    }

    public static async Task<EventResponse> CreateDraftAsync(HttpClient organizer, string seatingMode) =>
        await ReadAsync<EventResponse>(await organizer.PostAsJsonAsync("/api/organizer/events", new
        {
            title = "Afrobeats Night", description = "Live music", venue = "Eko Hotel", city = "Lagos",
            startsAtUtc = DateTime.UtcNow.AddDays(30), endsAtUtc = DateTime.UtcNow.AddDays(30).AddHours(5), seatingMode
        }));

    public static Task<HttpResponseMessage> OrderTiersAsync(HttpClient client, Guid eventId, Guid tierId, int quantity, string? key = null) =>
        PostWithKeyAsync(client, "/api/orders", new { eventId, items = new[] { new { tierId, quantity } } }, key);

    public static Task<HttpResponseMessage> OrderSeatsAsync(HttpClient client, Guid eventId, params Guid[] seatIds) =>
        PostWithKeyAsync(client, "/api/orders", new { eventId, seatIds });

    /// <summary>The whole simulated checkout: start payment, press "Pay", come back and verify.</summary>
    public static async Task<PaymentResultResponse> PayAsync(HttpClient client, Guid orderId, bool succeed = true)
    {
        var start = await ReadAsync<PaymentStartResponse>(await client.PostAsJsonAsync($"/api/orders/{orderId}/pay", new { callbackUrl = Callback }));
        var order = await ReadAsync<OrderResponse>(await client.GetAsync($"/api/orders/{orderId}"));

        if (!start.CompletedWithoutPayment)
        {
            var press = await client.PostAsync($"/api/payments/simulated/{order.PaymentReference}?succeed={succeed}", null);
            Assert.Equal(HttpStatusCode.NoContent, press.StatusCode);
        }

        return await ReadAsync<PaymentResultResponse>(
            await client.PostAsJsonAsync("/api/payments/verify", new { reference = order.PaymentReference ?? "" }));
    }

    public static Task<HttpResponseMessage> PostWithKeyAsync(HttpClient client, string url, object body, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            Assert.Fail($"Expected success but got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new InvalidOperationException("Empty body.");
    }
}
