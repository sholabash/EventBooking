using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Community;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Partners;
using EventBooking.Domain.Tickets;
using EventBooking.Domain.Users;

namespace EventBooking.Application.Services;

/// <summary>
/// Organizer extras: event photos, running the next edition, complimentary tickets for
/// creators, the referral programme and Partner API keys.
/// </summary>
public sealed class HostToolsService(
    IEventRepository events,
    IOrderRepository orders,
    ITicketRepository tickets,
    IUserRepository users,
    ICommunityRepository community,
    IInventory inventory,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    BookingSettings settings,
    TimeProvider time)
{
    // ---------------- Photos ----------------

    public async Task<IReadOnlyList<Guid>> AddPhotoAsync(Guid eventId, byte[] data, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        var existing = await community.GetPhotoIdsAsync(ev.Id, ct);
        if (existing.Count >= EventPhoto.MaxPerEvent)
            throw new DomainException($"An event can have up to {EventPhoto.MaxPerEvent} photos. Remove one first.");

        community.AddPhoto(EventPhoto.Create(ev.Id, data, existing.Count, Now));
        await unitOfWork.CommitAsync(ct);
        return await community.GetPhotoIdsAsync(ev.Id, ct);
    }

    public async Task<IReadOnlyList<Guid>> RemovePhotoAsync(Guid eventId, Guid photoId, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        var photo = await community.GetPhotoAsync(ev.Id, photoId, ct) ?? throw new NotFoundException("Photo", photoId);
        community.RemovePhoto(photo);
        await unitOfWork.CommitAsync(ct);
        return await community.GetPhotoIdsAsync(ev.Id, ct);
    }

    /// <summary>Public: photos of published events (and drafts, for their organizer).</summary>
    public async Task<EventPhoto> GetPhotoAsync(Guid eventId, Guid photoId, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct) ?? throw new NotFoundException("Event", eventId);
        if (ev.Status == EventStatus.Draft && currentUser.OptionalUserId != ev.OrganizerId && !currentUser.IsAdmin)
            throw new NotFoundException("Photo", photoId);
        return await community.GetPhotoAsync(eventId, photoId, ct) ?? throw new NotFoundException("Photo", photoId);
    }

    // ---------------- Next edition ----------------

    /// <summary>Copies the event (details, category, tiers) into a new draft in the same series.</summary>
    public async Task<EventResponse> CreateNextEditionAsync(Guid eventId, NextEditionRequest request, CancellationToken ct)
    {
        var previous = await GetOwnedAsync(eventId, ct);
        var next = Event.NextEditionOf(previous, AsUtc(request.StartsAtUtc), AsUtc(request.EndsAtUtc), Now);
        events.Add(next);
        await unitOfWork.CommitAsync(ct);
        return next.ToResponse(Now);
    }

    // ---------------- Complimentary tickets (creators, press) ----------------

    public async Task<ComplimentaryResponse> GiveComplimentaryAsync(Guid eventId, ComplimentaryRequest request, CancellationToken ct)
    {
        var ev = await GetOwnedAsync(eventId, ct);
        var recipient = await users.GetByEmailAsync(User.NormalizeEmail(request.Email), ct)
            ?? throw new DomainException("No account with that email. Ask them to sign up on Bash Event first.");
        var tier = ev.FindTier(request.TierId);

        var order = await unitOfWork.InTransactionAsync(async () =>
        {
            var now = Now;
            var comp = Order.Complimentary(ev, recipient.Id, tier, request.Quantity, $"comp-{Guid.NewGuid():N}", now);

            if (!await inventory.TryHoldTierAsync(tier.Id, request.Quantity, ct))
                throw new ConflictException($"Not enough '{tier.Name}' tickets left.");
            await inventory.ConfirmTierHoldAsync(tier.Id, request.Quantity, ct);

            comp.MarkPaid(now);
            orders.Add(comp);
            tickets.AddRange(Enumerable.Range(0, request.Quantity)
                .Select(_ => Ticket.Issue(comp.Id, ev.Id, tier.Id, tier.Name, null, recipient.Id, now)));
            return comp;
        }, ct);

        return new ComplimentaryResponse(order.Id, recipient.FullName, tier.Name, request.Quantity,
            $"{request.Quantity} free '{tier.Name}' ticket(s) sent to {recipient.FullName}. They're in their My tickets page now.");
    }

    // ---------------- Referrals ----------------

    public async Task<ReferralSummaryResponse> GetReferralsAsync(CancellationToken ct)
    {
        var me = await users.GetByIdAsync(currentUser.UserId, ct) ?? throw new AuthenticationFailedException();
        if (me.ReferralCode is null)
        {
            string code;
            do code = NewCode(); while (await community.GetUserByReferralCodeAsync(code, ct) is not null);
            me.SetReferralCode(code);
            try { await unitOfWork.CommitAsync(ct); }
            catch (DuplicateKeyException) { unitOfWork.Clear(); me = await users.GetByIdAsync(currentUser.UserId, ct) ?? me; }
        }

        var pct = settings.ReferralRewardPercent;
        var cap = settings.ReferralRewardCap;
        var hosts = (await community.GetReferredHostsAsync(me.Id, ct))
            .Select(h => new ReferredHostResponse(h.FullName, h.JoinedAtUtc, h.Events, h.Revenue,
                Math.Round(h.Revenue * pct / 100m, 2)))
            .ToList();
        var earned = Math.Min(cap, hosts.Sum(h => h.YourReward));

        return new ReferralSummaryResponse(me.ReferralCode!, pct, cap, "NGN", earned, hosts);
    }

    private static string NewCode()
    {
        const string alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        var chars = new char[User.ReferralCodeLength];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }

    // ---------------- Partner API keys ----------------

    public async Task<IReadOnlyList<ApiKeyResponse>> ListApiKeysAsync(CancellationToken ct)
    {
        await EnsureOrganizerAsync(ct);
        return (await community.GetApiKeysAsync(currentUser.UserId, ct)).Select(ToResponse).ToList();
    }

    public async Task<CreatedApiKeyResponse> CreateApiKeyAsync(string name, CancellationToken ct)
    {
        await EnsureOrganizerAsync(ct);
        var active = (await community.GetApiKeysAsync(currentUser.UserId, ct)).Count(k => k.IsActive);
        if (active >= ApiKey.MaxActivePerOrganizer)
            throw new DomainException($"You can have up to {ApiKey.MaxActivePerOrganizer} active keys. Revoke one first.");

        var (key, secret) = ApiKey.Create(currentUser.UserId, name, Now);
        community.AddApiKey(key);
        await unitOfWork.CommitAsync(ct);
        return new CreatedApiKeyResponse(ToResponse(key), secret);
    }

    public async Task RevokeApiKeyAsync(Guid keyId, CancellationToken ct)
    {
        var key = await community.GetApiKeyAsync(keyId, ct);
        if (key is null || key.OrganizerId != currentUser.UserId)
            throw new NotFoundException("API key", keyId);
        key.Revoke(Now);
        await unitOfWork.CommitAsync(ct);
    }

    private static ApiKeyResponse ToResponse(ApiKey k) => new(k.Id, k.Name, k.Prefix, k.CreatedAtUtc, k.LastUsedAtUtc, k.IsActive);

    // ---------------- Helpers ----------------

    private async Task EnsureOrganizerAsync(CancellationToken ct)
    {
        var user = await users.GetByIdAsync(currentUser.UserId, ct) ?? throw new AuthenticationFailedException();
        if (!user.CanOrganize)
            throw new ForbiddenException("Only organizer accounts can do this.");
    }

    private async Task<Event> GetOwnedAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct);
        if (ev is null || (ev.OrganizerId != currentUser.UserId && !currentUser.IsAdmin))
            throw new NotFoundException("Event", eventId);
        return ev;
    }

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value, DateTimeKind.Utc);

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}

/// <summary>
/// The Partner API: read-only access to ONE organizer's events with an API key
/// (header "X-Api-Key: be_..." or "Authorization: Bearer be_..."). Buyers are sent to our
/// own event page to pay, so partners never handle tickets or money.
/// </summary>
public sealed class PartnerService(
    ICommunityRepository community,
    IEventRepository events,
    IDashboardQueries dashboard,
    IUnitOfWork unitOfWork,
    TimeProvider time)
{
    /// <returns>The organizer the key belongs to. Throws 401 for a missing, wrong or revoked key.</returns>
    public async Task<Guid> AuthenticateAsync(string? secret, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(secret) || !secret.StartsWith(ApiKey.KeyStart, StringComparison.Ordinal) ||
            secret.Length != ApiKey.KeyStart.Length + ApiKey.SecretLength)
            throw new AuthenticationFailedException();

        var key = await community.GetApiKeyByHashAsync(ApiKey.Hash(secret), ct);
        if (key is null || !key.IsActive)
            throw new AuthenticationFailedException();

        // Record use at most once a minute (saves a write per request).
        var now = time.GetUtcNow().UtcDateTime;
        if (key.LastUsedAtUtc is null || now - key.LastUsedAtUtc > TimeSpan.FromMinutes(1))
        {
            key.MarkUsed(now);
            try { await unitOfWork.CommitAsync(ct); } catch (ConcurrencyConflictException) { unitOfWork.Clear(); }
        }
        return key.OrganizerId;
    }

    public async Task<IReadOnlyList<EventSummaryResponse>> ListEventsAsync(Guid organizerId, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return (await events.GetByOrganizerAsync(organizerId, ct))
            .Where(e => e.Status == nameof(EventStatus.Published) && e.StartsAtUtc > now && !e.IsPrivate)
            .OrderBy(e => e.StartsAtUtc)
            .ToList();
    }

    public async Task<PartnerEventResponse> GetEventAsync(Guid organizerId, Guid eventId, CancellationToken ct)
    {
        var ev = await GetPublishedOwnedAsync(organizerId, eventId, ct);
        return new PartnerEventResponse(ev.ToResponse(time.GetUtcNow().UtcDateTime), $"/events/{ev.Id}");
    }

    public async Task<EventDashboardResponse> GetSalesAsync(Guid organizerId, Guid eventId, CancellationToken ct) =>
        await dashboard.GetDashboardAsync(await GetPublishedOwnedAsync(organizerId, eventId, ct), ct);

    private async Task<Event> GetPublishedOwnedAsync(Guid organizerId, Guid eventId, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct);
        if (ev is null || ev.OrganizerId != organizerId || ev.Status == EventStatus.Draft)
            throw new NotFoundException("Event", eventId);
        return ev;
    }
}
