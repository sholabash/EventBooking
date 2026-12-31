using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;

namespace EventBooking.Application.Services;

/// <summary>
/// The admin backend. Every method checks the caller is an admin (the API also checks the token).
/// Admins can: see platform numbers, give or take admin access, suspend accounts, feature or
/// cancel any event, see every order and resale payout (and retry a stuck one), and delete chat messages.
/// </summary>
public sealed class AdminService(
    IAdminQueries queries,
    IUserRepository users,
    IEventRepository events,
    IOrderRepository orders,
    ICommunityRepository community,
    ResalePayouts payouts,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    BookingSettings settings,
    TimeProvider time)
{
    public Task<AdminOverviewResponse> GetOverviewAsync(CancellationToken ct)
    {
        EnsureAdmin();
        return queries.GetOverviewAsync(Now, settings, ct);
    }

    // ---------------- Users ----------------

    /// <param name="filter">"admins", "suspended", "google" or null for everyone.</param>
    public Task<PagedResult<AdminUserResponse>> SearchUsersAsync(string? search, string? filter, int page, CancellationToken ct)
    {
        EnsureAdmin();
        return queries.SearchUsersAsync(Clean(search), Clean(filter), Math.Max(page, 1), 25, ct);
    }

    public async Task<AdminUserDetailResponse> GetUserAsync(Guid userId, CancellationToken ct)
    {
        EnsureAdmin();
        var user = await queries.GetUserAsync(userId, ct) ?? throw new NotFoundException("User", userId);
        return new AdminUserDetailResponse(user,
            await orders.ListForUserAsync(userId, ct),
            await events.GetByOrganizerAsync(userId, ct));
    }

    /// <summary>Gives or takes admin access. The person must log in again for it to take effect.</summary>
    public async Task<AdminUserResponse> SetAdminAsync(Guid userId, bool admin, CancellationToken ct)
    {
        EnsureAdmin();
        if (!admin && userId == currentUser.UserId)
            throw new DomainException("You can't remove your own admin access. Ask another admin.");

        var user = await users.GetByIdAsync(userId, ct) ?? throw new NotFoundException("User", userId);
        if (admin && user.IsSuspended)
            throw new DomainException("Unsuspend this account before making it an admin.");

        if (admin) user.PromoteToAdmin();
        else user.RemoveAdmin();
        await unitOfWork.CommitAsync(ct);
        return await queries.GetUserAsync(userId, ct) ?? throw new NotFoundException("User", userId);
    }

    /// <summary>A suspended user can't log in (an open session ends when its token expires).</summary>
    public async Task<AdminUserResponse> SetSuspendedAsync(Guid userId, bool suspended, CancellationToken ct)
    {
        EnsureAdmin();
        if (suspended && userId == currentUser.UserId)
            throw new DomainException("You can't suspend your own account.");

        var user = await users.GetByIdAsync(userId, ct) ?? throw new NotFoundException("User", userId);
        if (suspended && user.Role == Domain.Users.UserRole.Admin)
            throw new DomainException("Remove this person's admin access before suspending them.");

        if (suspended) user.Suspend(Now);
        else user.Unsuspend();
        await unitOfWork.CommitAsync(ct);
        return await queries.GetUserAsync(userId, ct) ?? throw new NotFoundException("User", userId);
    }

    // ---------------- Events ----------------

    /// <param name="status">"Draft", "Published", "Cancelled", "Featured" or null for all.</param>
    public Task<PagedResult<AdminEventResponse>> SearchEventsAsync(string? search, string? status, int page, CancellationToken ct)
    {
        EnsureAdmin();
        return queries.SearchEventsAsync(Clean(search), Clean(status), Math.Max(page, 1), 25, ct);
    }

    /// <summary>Featured events show in their own row at the top of the home page.</summary>
    public async Task SetFeaturedAsync(Guid eventId, bool featured, CancellationToken ct)
    {
        EnsureAdmin();
        var ev = await events.GetByIdAsync(eventId, ct) ?? throw new NotFoundException("Event", eventId);
        if (featured && ev.Status != Domain.Events.EventStatus.Published)
            throw new DomainException("Only published events can be featured.");
        ev.SetFeatured(featured);
        await unitOfWork.CommitAsync(ct);
    }

    // ---------------- Money ----------------

    public Task<PagedResult<AdminOrderResponse>> SearchOrdersAsync(string? search, string? status, int page, CancellationToken ct)
    {
        EnsureAdmin();
        return queries.SearchOrdersAsync(Clean(search), Clean(status), Math.Max(page, 1), 25, ct);
    }

    public Task<IReadOnlyList<AdminPayoutResponse>> GetPayoutsAsync(CancellationToken ct)
    {
        EnsureAdmin();
        return queries.GetPayoutsAsync(Now, ct);
    }

    /// <summary>Tries a waiting resale payout again now (the background job also retries every 30 seconds).</summary>
    public async Task<bool> RetryPayoutAsync(Guid ticketId, CancellationToken ct)
    {
        EnsureAdmin();
        return await payouts.PayOneAsync(ticketId, ct);
    }

    // ---------------- Moderation ----------------

    public Task<PagedResult<AdminMessageResponse>> GetMessagesAsync(string? search, int page, CancellationToken ct)
    {
        EnsureAdmin();
        return queries.GetMessagesAsync(Clean(search), Math.Max(page, 1), 50, ct);
    }

    // ---------------- Activity feed ----------------

    public Task<PagedResult<AdminActivityResponse>> GetActivityAsync(string? area, string? search, bool importantOnly, int page, CancellationToken ct)
    {
        EnsureAdmin();
        return queries.GetActivityAsync(Clean(area), Clean(search), importantOnly, Math.Max(1, page), 50, ct);
    }

    public async Task<UnseenCountResponse> CountUnseenActivityAsync(CancellationToken ct)
    {
        EnsureAdmin();
        var me = await users.GetByIdAsync(currentUser.UserId, ct) ?? throw new NotFoundException("User", currentUser.UserId);
        return new UnseenCountResponse(await queries.CountUnseenActivityAsync(me.Id, me.ActivitySeenAtUtc, ct));
    }

    public async Task MarkActivitySeenAsync(CancellationToken ct)
    {
        EnsureAdmin();
        var me = await users.GetByIdAsync(currentUser.UserId, ct) ?? throw new NotFoundException("User", currentUser.UserId);
        me.MarkActivitySeen(Now);
        await unitOfWork.CommitAsync(ct);
    }

    public async Task DeleteMessageAsync(Guid messageId, CancellationToken ct)
    {
        EnsureAdmin();
        var message = await community.GetMessageAsync(messageId, ct) ?? throw new NotFoundException("Message", messageId);
        message.Delete(Now);
        await unitOfWork.CommitAsync(ct);
    }

    // ---------------- Helpers ----------------

    private void EnsureAdmin()
    {
        if (!currentUser.IsAdmin)
            throw new ForbiddenException("Admins only.");
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
