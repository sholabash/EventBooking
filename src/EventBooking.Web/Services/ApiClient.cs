using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EventBooking.Application.DTOs;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace EventBooking.Web.Services;

/// <summary>An error from the API, with a message we can show.</summary>
public sealed class ApiException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>
/// One method per API endpoint. The token, Idempotency-Key and error messages are handled
/// in ONE place (SendCoreAsync), so pages stay short.
/// </summary>
public sealed class ApiClient(HttpClient http, AuthState auth, NavigationManager navigation, IJSRuntime js)
{
    // ---------- Auth ----------
    public Task<AuthResponse> RegisterAsync(RegisterRequest request) =>
        SendAsync<AuthResponse>(HttpMethod.Post, "api/auth/register", request);

    public Task<AuthResponse> LoginAsync(string email, string password) =>
        SendAsync<AuthResponse>(HttpMethod.Post, "api/auth/login", new LoginRequest { Email = email, Password = password });

    // ---------- Public catalogue ----------
    public Task<PagedResult<EventSummaryResponse>> SearchEventsAsync(string? search, string? city, int page) =>
        SendAsync<PagedResult<EventSummaryResponse>>(HttpMethod.Get,
            $"api/events?page={page}&pageSize=12&search={Uri.EscapeDataString(search ?? "")}&city={Uri.EscapeDataString(city ?? "")}");

    public Task<EventResponse> GetEventAsync(Guid id) => SendAsync<EventResponse>(HttpMethod.Get, $"api/events/{id}");

    public Task<SeatMapResponse> GetSeatMapAsync(Guid id) => SendAsync<SeatMapResponse>(HttpMethod.Get, $"api/events/{id}/seats");

    /// <summary>Real events happening in the city, from Google Events (via our API + SerpApi).</summary>
    public Task<DiscoverResponse> GetDiscoverAsync(string city, string? query) =>
        SendAsync<DiscoverResponse>(HttpMethod.Get,
            $"api/discover?city={Uri.EscapeDataString(city)}&q={Uri.EscapeDataString(query ?? "")}");

    // ---------- Orders + payment ----------
    public Task<OrderResponse> CreateOrderAsync(CreateOrderRequest request, string idempotencyKey) =>
        SendAsync<OrderResponse>(HttpMethod.Post, "api/orders", request, idempotencyKey);

    public Task<List<OrderSummaryResponse>> GetOrdersAsync() => SendAsync<List<OrderSummaryResponse>>(HttpMethod.Get, "api/orders");

    public Task<OrderResponse> GetOrderAsync(Guid id) => SendAsync<OrderResponse>(HttpMethod.Get, $"api/orders/{id}");

    public Task<PaymentStartResponse> StartPaymentAsync(Guid id, string callbackUrl) =>
        SendAsync<PaymentStartResponse>(HttpMethod.Post, $"api/orders/{id}/pay", new StartPaymentRequest { CallbackUrl = callbackUrl });

    public Task CancelOrderAsync(Guid id) => SendNoContentAsync(HttpMethod.Post, $"api/orders/{id}/cancel");

    public Task<OrderResponse> RefundOrderAsync(Guid id) => SendAsync<OrderResponse>(HttpMethod.Post, $"api/orders/{id}/refund");

    public Task<PaymentResultResponse> VerifyPaymentAsync(string reference) =>
        SendAsync<PaymentResultResponse>(HttpMethod.Post, "api/payments/verify", new VerifyPaymentRequest { Reference = reference });

    public Task CompleteSimulatedPaymentAsync(string reference, bool succeed) =>
        SendNoContentAsync(HttpMethod.Post, $"api/payments/simulated/{Uri.EscapeDataString(reference)}?succeed={succeed.ToString().ToLowerInvariant()}");

    // ---------- Tickets + waitlist ----------
    public Task<List<TicketResponse>> GetTicketsAsync() => SendAsync<List<TicketResponse>>(HttpMethod.Get, "api/tickets");

    /// <summary>The QR image as a data: URL (an &lt;img src&gt; can't send our Authorization header).</summary>
    public async Task<string> GetTicketQrDataUrlAsync(Guid ticketId)
    {
        using var response = await SendCoreAsync(HttpMethod.Get, $"api/tickets/{ticketId}/qr");
        return "data:image/png;base64," + Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync());
    }

    public Task<WaitlistEntryResponse> JoinWaitlistAsync(Guid eventId, Guid tierId, int quantity) =>
        SendAsync<WaitlistEntryResponse>(HttpMethod.Post, $"api/events/{eventId}/waitlist", new JoinWaitlistRequest { TierId = tierId, Quantity = quantity });

    public Task<List<WaitlistEntryResponse>> GetWaitlistAsync() => SendAsync<List<WaitlistEntryResponse>>(HttpMethod.Get, "api/waitlist");

    public Task LeaveWaitlistAsync(Guid entryId) => SendNoContentAsync(HttpMethod.Delete, $"api/waitlist/{entryId}");

    // ---------- Organizer ----------
    private const string Org = "api/organizer/events";

    public Task<List<EventSummaryResponse>> GetMyEventsAsync() => SendAsync<List<EventSummaryResponse>>(HttpMethod.Get, Org);
    public Task<EventResponse> CreateEventAsync(EventDetailsRequest r) => SendAsync<EventResponse>(HttpMethod.Post, Org, r);
    public Task<EventResponse> UpdateEventAsync(Guid id, EventDetailsRequest r) => SendAsync<EventResponse>(HttpMethod.Put, $"{Org}/{id}", r);
    public Task<EventResponse> AddTierAsync(Guid id, AddTierRequest r) => SendAsync<EventResponse>(HttpMethod.Post, $"{Org}/{id}/tiers", r);
    public Task<EventResponse> RemoveTierAsync(Guid id, Guid tierId) => SendAsync<EventResponse>(HttpMethod.Delete, $"{Org}/{id}/tiers/{tierId}");
    public Task<SeatMapResponse> AddSeatSectionAsync(Guid id, AddSeatSectionRequest r) => SendAsync<SeatMapResponse>(HttpMethod.Post, $"{Org}/{id}/seat-sections", r);
    public Task<EventResponse> PublishEventAsync(Guid id) => SendAsync<EventResponse>(HttpMethod.Post, $"{Org}/{id}/publish");
    public Task<EventDashboardResponse> GetDashboardAsync(Guid id) => SendAsync<EventDashboardResponse>(HttpMethod.Get, $"{Org}/{id}/dashboard");

    public async Task<string> CancelEventAsync(Guid id)
    {
        var result = await SendAsync<JsonElement>(HttpMethod.Post, $"{Org}/{id}/cancel");
        return result.TryGetProperty("message", out var m) ? m.GetString() ?? "Cancelled." : "Cancelled.";
    }

    public Task<PagedResult<AttendeeResponse>> GetAttendeesAsync(Guid id, string? search, int page) =>
        SendAsync<PagedResult<AttendeeResponse>>(HttpMethod.Get, $"{Org}/{id}/attendees?page={page}&pageSize=25&search={Uri.EscapeDataString(search ?? "")}");

    public Task<CheckInResponse> CheckInAsync(Guid id, string code) =>
        SendAsync<CheckInResponse>(HttpMethod.Post, $"{Org}/{id}/check-in", new CheckInRequest { Code = code });

    // ---------- Plumbing ----------
    private static DateTime _lastWakeUtc = DateTime.MinValue;

    /// <summary>
    /// The host's "sleeping" page only starts the container from a script that runs in a real
    /// browser page, so background requests alone never wake it. Load that page once in a
    /// hidden iframe (see wakeApi in index.html), then keep retrying.
    /// </summary>
    private async Task WakeApiAsync()
    {
        // At most once every 3 minutes: the API can fall asleep again later in the same visit.
        if (http.BaseAddress is null || DateTime.UtcNow - _lastWakeUtc < TimeSpan.FromMinutes(3)) return;
        _lastWakeUtc = DateTime.UtcNow;
        try { await js.InvokeVoidAsync("wakeApi", new Uri(http.BaseAddress, "api/health").ToString()); }
        catch (JSException) { }
    }

    private static readonly TimeSpan WakeUpTimeout = TimeSpan.FromSeconds(150);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(4);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body = null, string? idempotencyKey = null)
    {
        using var response = await SendCoreAsync(method, url, body, idempotencyKey);
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new ApiException(500, "The API returned an empty response.");
    }

    private async Task SendNoContentAsync(HttpMethod method, string url)
    {
        using var response = await SendCoreAsync(method, url);
    }

    private async Task<HttpResponseMessage> SendCoreAsync(HttpMethod method, string url, object? body = null, string? idempotencyKey = null)
    {
        // The free hosting puts the API to sleep after 15 idle minutes. While it wakes up (about a
        // minute) requests fail at the network level, so we keep retrying for a while instead of
        // showing an error. Safe to repeat: nothing reached the API, and orders carry an
        // Idempotency-Key anyway.
        HttpResponseMessage? response = null;
        var giveUpAt = DateTime.UtcNow + WakeUpTimeout;
        while (response is null)
        {
            using var request = new HttpRequestMessage(method, url);
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType());
            if (auth.AccessToken is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);

            try
            {
                response = await http.SendAsync(request);
            }
            catch (HttpRequestException)
            {
                await WakeApiAsync();
                if (DateTime.UtcNow >= giveUpAt)
                    throw new ApiException(0, "The server is still waking up (free hosting sleeps when idle). Please refresh in a minute.");
                await Task.Delay(RetryDelay);
            }
        }

        if (response!.IsSuccessStatusCode)
            return response;

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized && auth.AccessToken is not null)
            {
                await auth.LogoutAsync();
                navigation.NavigateTo($"login?returnUrl={Uri.EscapeDataString(navigation.ToBaseRelativePath(navigation.Uri))}");
                throw new ApiException(401, "Your session expired. Please log in again.");
            }

            throw new ApiException((int)response.StatusCode, await ReadErrorAsync(response));
        }
    }

    /// <summary>Problem Details: validation errors in "errors", business errors in "detail".</summary>
    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return "Too many attempts. Please wait a minute.";
        if (response.StatusCode == HttpStatusCode.Forbidden) return "You don't have access to this.";

        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                return string.Join(" ", errors.EnumerateObject().SelectMany(f => f.Value.EnumerateArray()).Select(m => m.GetString()));
            if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                return detail.GetString()!;
            if (root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                return title.GetString()!;
        }
        catch (JsonException) { }

        return $"Request failed ({(int)response.StatusCode}).";
    }
}
