using System.Text.Json;
using EventBooking.Application.DTOs;
using Microsoft.JSInterop;

namespace EventBooking.Web.Services;

/// <summary>
/// Who is logged in. Saved in localStorage so a refresh keeps you logged in until the token expires.
/// (Trade-off: JavaScript can read localStorage, so an XSS bug could steal the token. Production
/// apps often use HttpOnly cookies instead; for a portfolio demo this keeps things simple.)
/// </summary>
public sealed class AuthState(IJSRuntime js)
{
    private const string StorageKey = "eventbooking.session";
    private AuthResponse? _session;

    public string? AccessToken => IsLoggedIn ? _session!.AccessToken : null;
    public string FullName => _session?.FullName ?? "";
    public string FirstName => FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    public bool IsLoggedIn => _session is not null && _session.ExpiresAtUtc > DateTime.UtcNow;

    /// <summary>Everyone who is signed in can host events (shows the "Host" menu).</summary>
    public bool IsOrganizer => IsLoggedIn;

    /// <summary>Shows the Admin menu. The API checks the role in the token on every admin call.</summary>
    public bool IsAdmin => IsLoggedIn && _session!.Role == "Admin";

    public event Action? Changed;

    public async Task LoadAsync()
    {
        var json = await js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
        if (string.IsNullOrEmpty(json)) return;

        try { _session = JsonSerializer.Deserialize<AuthResponse>(json); }
        catch (JsonException) { _session = null; }

        if (!IsLoggedIn) await LogoutAsync();
    }

    public async Task LoginAsync(AuthResponse session)
    {
        _session = session;
        await js.InvokeVoidAsync("localStorage.setItem", StorageKey, JsonSerializer.Serialize(session));
        Changed?.Invoke();
    }

    public async Task LogoutAsync()
    {
        _session = null;
        await js.InvokeVoidAsync("localStorage.removeItem", StorageKey);
        Changed?.Invoke();
    }
}
