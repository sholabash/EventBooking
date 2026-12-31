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

    public Task<AuthConfigResponse> GetAuthConfigAsync() => SendAsync<AuthConfigResponse>(HttpMethod.Get, "api/auth/config");

    public Task<AuthResponse> GoogleLoginAsync(string idToken) =>
        SendAsync<AuthResponse>(HttpMethod.Post, "api/auth/google", new GoogleLoginRequest { IdToken = idToken });

    public Task<MessageResponse> ForgotPasswordAsync(string email) =>
        SendAsync<MessageResponse>(HttpMethod.Post, "api/auth/forgot-password", new ForgotPasswordRequest { Email = email });

    public Task<AuthResponse> ResetPasswordAsync(string token, string password) =>
        SendAsync<AuthResponse>(HttpMethod.Post, "api/auth/reset-password", new ResetPasswordRequest { Token = token, Password = password });

    // ---------- Public catalogue ----------
    public Task<PagedResult<EventSummaryResponse>> SearchEventsAsync(string? search, string? city, int page,
        string? category = null, string? when = null, int pageSize = 12) =>
        SendAsync<PagedResult<EventSummaryResponse>>(HttpMethod.Get,
            $"api/events?page={page}&pageSize={pageSize}&search={Uri.EscapeDataString(search ?? "")}&city={Uri.EscapeDataString(city ?? "")}" +
            $"&category={Uri.EscapeDataString(category ?? "")}&when={Uri.EscapeDataString(when ?? "")}");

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

    // ---------- Community: follow + chat ----------
    public Task<CommunityResponse> GetCommunityAsync(Guid eventId, DateTime? afterUtc = null) =>
        SendAsync<CommunityResponse>(HttpMethod.Get,
            $"api/events/{eventId}/community{(afterUtc is { } a ? "?after=" + Uri.EscapeDataString(a.ToString("O")) : "")}");

    public Task<CommunityResponse> FollowAsync(Guid eventId) => SendAsync<CommunityResponse>(HttpMethod.Post, $"api/events/{eventId}/community/follow");

    public Task<CommunityResponse> UnfollowAsync(Guid eventId) => SendAsync<CommunityResponse>(HttpMethod.Delete, $"api/events/{eventId}/community/follow");

    public Task<ChatMessageResponse> PostMessageAsync(Guid eventId, string body) =>
        SendAsync<ChatMessageResponse>(HttpMethod.Post, $"api/events/{eventId}/community/messages", new PostMessageRequest { Body = body });

    public Task DeleteMessageAsync(Guid eventId, Guid messageId) =>
        SendNoContentAsync(HttpMethod.Delete, $"api/events/{eventId}/community/messages/{messageId}");

    // ---------- Photos + calendar (public URLs point straight at the API) ----------
    public string PhotoUrl(Guid eventId, Guid photoId) => new Uri(http.BaseAddress!, $"api/events/{eventId}/photos/{photoId}").ToString();

    public string CalendarUrl(Guid eventId) => new Uri(http.BaseAddress!, $"api/events/{eventId}/calendar.ics").ToString();

    public Task<List<Guid>> UploadPhotoAsync(Guid eventId, byte[] data, string fileName, string contentType) =>
        SendAsync<List<Guid>>(HttpMethod.Post, $"{Org}/{eventId}/photos", new FileUpload(data, fileName, contentType));

    public Task<List<Guid>> RemovePhotoAsync(Guid eventId, Guid photoId) =>
        SendAsync<List<Guid>>(HttpMethod.Delete, $"{Org}/{eventId}/photos/{photoId}");

    // ---------- Host tools ----------
    public Task<EventResponse> CreateNextEditionAsync(Guid eventId, NextEditionRequest r) =>
        SendAsync<EventResponse>(HttpMethod.Post, $"api/organizer/events/{eventId}/next-edition", r);

    public Task<ComplimentaryResponse> GiveComplimentaryAsync(Guid eventId, ComplimentaryRequest r) =>
        SendAsync<ComplimentaryResponse>(HttpMethod.Post, $"api/organizer/events/{eventId}/complimentary", r);

    public Task<ReferralSummaryResponse> GetReferralsAsync() => SendAsync<ReferralSummaryResponse>(HttpMethod.Get, "api/organizer/referrals");

    public Task<List<ApiKeyResponse>> GetApiKeysAsync() => SendAsync<List<ApiKeyResponse>>(HttpMethod.Get, "api/organizer/api-keys");

    public Task<CreatedApiKeyResponse> CreateApiKeyAsync(string name) =>
        SendAsync<CreatedApiKeyResponse>(HttpMethod.Post, "api/organizer/api-keys", new CreateApiKeyRequest { Name = name });

    public Task RevokeApiKeyAsync(Guid keyId) => SendNoContentAsync(HttpMethod.Delete, $"api/organizer/api-keys/{keyId}");

    // ---------- Admin ----------
    private static string Q(string? v) => Uri.EscapeDataString(v ?? "");

    public Task<PagedResult<AdminActivityResponse>> AdminActivityAsync(string? area, string? search, bool importantOnly, int page) =>
        SendAsync<PagedResult<AdminActivityResponse>>(HttpMethod.Get,
            $"api/admin/activity?page={page}&important={importantOnly.ToString().ToLowerInvariant()}&area={Uri.EscapeDataString(area ?? "")}&search={Uri.EscapeDataString(search ?? "")}");
    public Task<UnseenCountResponse> AdminUnseenActivityAsync() => SendAsync<UnseenCountResponse>(HttpMethod.Get, "api/admin/activity/unseen");
    public async Task AdminMarkActivitySeenAsync()
    {
        using var _ = await SendCoreAsync(HttpMethod.Post, "api/admin/activity/seen");
    }

    public Task<AdminOverviewResponse> AdminOverviewAsync() => SendAsync<AdminOverviewResponse>(HttpMethod.Get, "api/admin/overview");

    public Task<PagedResult<AdminUserResponse>> AdminUsersAsync(string? search, string? filter, int page) =>
        SendAsync<PagedResult<AdminUserResponse>>(HttpMethod.Get, $"api/admin/users?search={Q(search)}&filter={Q(filter)}&page={page}");

    public Task<AdminUserDetailResponse> AdminUserAsync(Guid id) => SendAsync<AdminUserDetailResponse>(HttpMethod.Get, $"api/admin/users/{id}");

    public Task<AdminUserResponse> AdminSetAdminAsync(Guid id, bool value) =>
        SendAsync<AdminUserResponse>(HttpMethod.Put, $"api/admin/users/{id}/admin", new SetFlagRequest { Value = value });

    public Task<AdminUserResponse> AdminSetSuspendedAsync(Guid id, bool value) =>
        SendAsync<AdminUserResponse>(HttpMethod.Put, $"api/admin/users/{id}/suspended", new SetFlagRequest { Value = value });

    public Task<PagedResult<AdminEventResponse>> AdminEventsAsync(string? search, string? status, int page) =>
        SendAsync<PagedResult<AdminEventResponse>>(HttpMethod.Get, $"api/admin/events?search={Q(search)}&status={Q(status)}&page={page}");

    public Task AdminSetFeaturedAsync(Guid id, bool value) => SendNoContentWithBodyAsync(HttpMethod.Put, $"api/admin/events/{id}/featured", new SetFlagRequest { Value = value });

    public Task<PagedResult<AdminOrderResponse>> AdminOrdersAsync(string? search, string? status, int page) =>
        SendAsync<PagedResult<AdminOrderResponse>>(HttpMethod.Get, $"api/admin/orders?search={Q(search)}&status={Q(status)}&page={page}");

    public Task<List<AdminPayoutResponse>> AdminPayoutsAsync() => SendAsync<List<AdminPayoutResponse>>(HttpMethod.Get, "api/admin/payouts");

    public Task<MessageResponse> AdminRetryPayoutAsync(Guid ticketId) =>
        SendAsync<MessageResponse>(HttpMethod.Post, $"api/admin/payouts/{ticketId}/retry");

    public Task<PagedResult<AdminMessageResponse>> AdminMessagesAsync(string? search, int page) =>
        SendAsync<PagedResult<AdminMessageResponse>>(HttpMethod.Get, $"api/admin/messages?search={Q(search)}&page={page}");

    public Task AdminDeleteMessageAsync(Guid id) => SendNoContentAsync(HttpMethod.Delete, $"api/admin/messages/{id}");

    // ---------- Squad tickets ----------
    public Task<OrderResponse> StartSquadAsync(Guid orderId) => SendAsync<OrderResponse>(HttpMethod.Post, $"api/orders/{orderId}/squad");

    public Task<SquadResponse> GetSquadAsync(string code) =>
        SendAsync<SquadResponse>(HttpMethod.Get, $"api/squads/{Uri.EscapeDataString(code)}");

    public Task<OrderResponse> JoinSquadAsync(string code) =>
        SendAsync<OrderResponse>(HttpMethod.Post, $"api/squads/{Uri.EscapeDataString(code)}/join");

    public Task<SquadChatResponse> GetSquadChatAsync(string code, DateTime? afterUtc = null) =>
        SendAsync<SquadChatResponse>(HttpMethod.Get,
            $"api/squads/{Uri.EscapeDataString(code)}/chat{(afterUtc is { } a ? "?after=" + Uri.EscapeDataString(a.ToString("O")) : "")}");

    public Task<SquadChatItem> PostSquadChatAsync(string code, string body) =>
        SendAsync<SquadChatItem>(HttpMethod.Post, $"api/squads/{Uri.EscapeDataString(code)}/chat", new PostMessageRequest { Body = body });

    // ---------- Fair resale ----------
    public Task<ResaleActionResponse> ListForResaleAsync(Guid ticketId) =>
        SendAsync<ResaleActionResponse>(HttpMethod.Post, $"api/tickets/{ticketId}/resale");

    public Task<ResaleActionResponse> UnlistAsync(Guid ticketId) =>
        SendAsync<ResaleActionResponse>(HttpMethod.Delete, $"api/tickets/{ticketId}/resale");

    public Task<OrderResponse> BuyResaleAsync(Guid eventId, Guid tierId, string idempotencyKey) =>
        SendAsync<OrderResponse>(HttpMethod.Post, $"api/events/{eventId}/resale/{tierId}", null, idempotencyKey);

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

    public Task<TicketResponse> SetTicketNameAsync(Guid ticketId, string? name) =>
        SendAsync<TicketResponse>(HttpMethod.Put, $"api/tickets/{ticketId}/name", new SetGuestNameRequest { Name = name });

    // ---------- Send a ticket to a friend ----------
    public Task<TicketShareResponse> ShareTicketAsync(Guid ticketId) =>
        SendAsync<TicketShareResponse>(HttpMethod.Post, $"api/tickets/{ticketId}/share");
    public async Task CancelTicketShareAsync(Guid ticketId)
    {
        using var _ = await SendCoreAsync(HttpMethod.Delete, $"api/tickets/{ticketId}/share");
    }
    public Task<SharedTicketResponse> GetSharedTicketAsync(string token) =>
        SendAsync<SharedTicketResponse>(HttpMethod.Get, $"api/shared-tickets/{Uri.EscapeDataString(token)}");
    public Task<TicketResponse> ClaimSharedTicketAsync(string token) =>
        SendAsync<TicketResponse>(HttpMethod.Post, $"api/shared-tickets/{Uri.EscapeDataString(token)}/claim");

    public Task<WalletLinkResponse> GetGoogleWalletLinkAsync(Guid ticketId) =>
        SendAsync<WalletLinkResponse>(HttpMethod.Get, $"api/tickets/{ticketId}/google-wallet");

    public Task<WaitlistEntryResponse> JoinWaitlistAsync(Guid eventId, Guid tierId, int quantity) =>
        SendAsync<WaitlistEntryResponse>(HttpMethod.Post, $"api/events/{eventId}/waitlist", new JoinWaitlistRequest { TierId = tierId, Quantity = quantity });

    public Task<List<WaitlistEntryResponse>> GetWaitlistAsync() => SendAsync<List<WaitlistEntryResponse>>(HttpMethod.Get, "api/waitlist");

    public Task LeaveWaitlistAsync(Guid entryId) => SendNoContentAsync(HttpMethod.Delete, $"api/waitlist/{entryId}");

    // ---------- Organizer ----------
    private const string Org = "api/organizer/events";

    public Task<List<EventSummaryResponse>> GetMyEventsAsync() => SendAsync<List<EventSummaryResponse>>(HttpMethod.Get, Org);
    public Task<EventResponse> CreateEventAsync(EventDetailsRequest r) => SendAsync<EventResponse>(HttpMethod.Post, Org, r);
    public Task<EventResponse> UpdateEventAsync(Guid id, EventDetailsRequest r) => SendAsync<EventResponse>(HttpMethod.Put, $"{Org}/{id}", r);
    public Task<EventResponse> SwitchToTicketCountsAsync(Guid id) => SendAsync<EventResponse>(HttpMethod.Post, $"{Org}/{id}/switch-to-ticket-counts");
    public Task<EventResponse> UpdateTierAsync(Guid id, Guid tierId, UpdateTierRequest r) => SendAsync<EventResponse>(HttpMethod.Put, $"{Org}/{id}/tiers/{tierId}", r);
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

    // ---------- Door team ----------
    public Task<List<ScannerLinkResponse>> GetDoorLinksAsync(Guid eventId) =>
        SendAsync<List<ScannerLinkResponse>>(HttpMethod.Get, $"{Org}/{eventId}/door-links");
    public Task<ScannerLinkCreatedResponse> CreateDoorLinkAsync(Guid eventId, string name) =>
        SendAsync<ScannerLinkCreatedResponse>(HttpMethod.Post, $"{Org}/{eventId}/door-links", new CreateScannerLinkRequest { Name = name });
    public Task<ScannerLinkResponse> RevokeDoorLinkAsync(Guid eventId, Guid linkId) =>
        SendAsync<ScannerLinkResponse>(HttpMethod.Delete, $"{Org}/{eventId}/door-links/{linkId}");
    public Task<ScannerSessionResponse> OpenDoorLinkAsync(string token) =>
        SendAsync<ScannerSessionResponse>(HttpMethod.Get, $"api/scan/{Uri.EscapeDataString(token)}");
    public Task<CheckInResponse> DoorCheckInAsync(string token, string code) =>
        SendAsync<CheckInResponse>(HttpMethod.Post, $"api/scan/{Uri.EscapeDataString(token)}/check-in", new CheckInRequest { Code = code });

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

    private static readonly TimeSpan WakeUpTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan HealthPollDelay = TimeSpan.FromSeconds(8);
    private static Task? _waitForApi;

    /// <summary>
    /// One shared wait for the whole page: every request that finds the API asleep awaits the SAME
    /// task, which opens the wake-up page once and checks /api/health every 8 seconds. (Retrying
    /// each request every few seconds tripped the host's 100-requests-per-minute limit.)
    /// </summary>
    private Task WaitForApiAsync(DateTime giveUpAt)
    {
        var current = _waitForApi;
        if (current is null || current.IsCompleted)
            _waitForApi = current = PollUntilAwakeAsync(giveUpAt);
        return current;
    }

    private async Task PollUntilAwakeAsync(DateTime giveUpAt)
    {
        await WakeApiAsync();
        while (DateTime.UtcNow < giveUpAt)
        {
            await Task.Delay(HealthPollDelay);
            try
            {
                using var health = await http.GetAsync("api/health");
                if (health.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
        }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body = null, string? idempotencyKey = null)
    {
        using var response = await SendCoreAsync(method, url, body, idempotencyKey);
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new ApiException(500, "The API returned an empty response.");
    }

    private async Task SendNoContentAsync(HttpMethod method, string url)
    {
        using var response = await SendCoreAsync(method, url);
    }

    private async Task SendNoContentWithBodyAsync(HttpMethod method, string url, object body)
    {
        using var response = await SendCoreAsync(method, url, body);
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
            if (body is FileUpload file)
            {
                // Built fresh on every attempt: a request's content can't be sent twice.
                var form = new MultipartFormDataContent();
                var part = new ByteArrayContent(file.Data);
                part.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
                form.Add(part, "file", file.FileName);
                request.Content = form;
            }
            else if (body is not null) request.Content = JsonContent.Create(body, body.GetType());
            if (auth.AccessToken is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);

            try
            {
                response = await http.SendAsync(request);
            }
            catch (HttpRequestException)
            {
                if (DateTime.UtcNow >= giveUpAt)
                    throw new ApiException(0, "The server is still waking up (free hosting sleeps when idle). Please refresh in a minute.");
                await WaitForApiAsync(giveUpAt);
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

    /// <summary>A file to send as multipart/form-data (field name "file").</summary>
    private sealed record FileUpload(byte[] Data, string FileName, string ContentType);
}
