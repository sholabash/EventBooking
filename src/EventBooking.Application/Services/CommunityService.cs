using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Community;
using EventBooking.Domain.Events;

namespace EventBooking.Application.Services;

/// <summary>
/// Event communities: Follow (no ticket needed) and a chat room per event SERIES, so the people
/// and the conversation carry over to the next edition. Members = followers, ticket holders and
/// the organizer. The web page polls GetAsync with "after" for new messages.
/// </summary>
public sealed class CommunityService(
    ICommunityRepository community,
    IEventRepository events,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider time)
{
    private static readonly TimeSpan MinGapBetweenMessages = TimeSpan.FromSeconds(2);
    private const int PageSize = 50;

    public async Task<CommunityResponse> GetAsync(Guid eventId, DateTime? afterUtc, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        return await BuildAsync(ev, afterUtc, ct);
    }

    public async Task<CommunityResponse> FollowAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        var userId = currentUser.UserId;
        if (await community.GetFollowAsync(ev.SeriesId, userId, ct) is null)
        {
            community.AddFollow(EventFollow.Create(ev.SeriesId, userId, Now));
            try { await unitOfWork.CommitAsync(ct); }
            catch (DuplicateKeyException) { unitOfWork.Clear(); } // double click: already following
        }
        return await BuildAsync(ev, null, ct);
    }

    public async Task<CommunityResponse> UnfollowAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        if (await community.GetFollowAsync(ev.SeriesId, currentUser.UserId, ct) is { } follow)
        {
            community.RemoveFollow(follow);
            await unitOfWork.CommitAsync(ct);
        }
        return await BuildAsync(ev, null, ct);
    }

    public async Task<ChatMessageResponse> PostAsync(Guid eventId, string body, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        var userId = currentUser.UserId;
        if (ev.Status == EventStatus.Cancelled)
            throw new DomainException("This event was cancelled, so its chat is closed.");
        if (!await IsMemberAsync(ev, userId, ct))
            throw new ForbiddenException("Follow the event (or get a ticket) to join the chat.");

        var last = await community.GetLastMessageTimeAsync(ev.SeriesId, userId, ct);
        if (last is { } at && Now - at < MinGapBetweenMessages)
            throw new ConflictException("You're sending messages too fast. Wait a moment.");

        var message = ChatMessage.Create(ev.SeriesId, ev.Id, userId, body, Now);
        community.AddMessage(message);
        await unitOfWork.CommitAsync(ct);

        return new ChatMessageResponse(message.Id, "You", userId == ev.OrganizerId, true, message.Body, false, message.SentAtUtc);
    }

    /// <summary>Authors can delete their own messages; the organizer (and admins) can delete any.</summary>
    public async Task DeleteMessageAsync(Guid eventId, Guid messageId, CancellationToken ct)
    {
        var ev = await GetVisibleAsync(eventId, ct);
        var message = await community.GetMessageAsync(messageId, ct);
        if (message is null || message.SeriesId != ev.SeriesId)
            throw new NotFoundException("Message", messageId);
        if (message.UserId != currentUser.UserId && !CanModerate(ev))
            throw new ForbiddenException("You can only delete your own messages.");

        message.Delete(Now);
        await unitOfWork.CommitAsync(ct);
    }

    private async Task<CommunityResponse> BuildAsync(Event ev, DateTime? afterUtc, CancellationToken ct)
    {
        var me = currentUser.OptionalUserId;
        var following = me is { } id && await community.GetFollowAsync(ev.SeriesId, id, ct) is not null;
        var member = me is { } uid && (following || await IsMemberAsync(ev, uid, ct));

        IReadOnlyList<ChatMessageResponse> messages = member
            ? await community.GetMessagesAsync(ev.SeriesId, ev.OrganizerId, me, afterUtc, PageSize, ct)
            : [];

        return new CommunityResponse(ev.Id, ev.SeriesId,
            await community.CountFollowersAsync(ev.SeriesId, ct),
            await community.CountMembersAsync(ev.SeriesId, ct),
            following, member, member && CanModerate(ev), messages);
    }

    private async Task<bool> IsMemberAsync(Event ev, Guid userId, CancellationToken ct) =>
        userId == ev.OrganizerId || currentUser.IsAdmin
        || await community.GetFollowAsync(ev.SeriesId, userId, ct) is not null
        || await community.HasTicketInSeriesAsync(ev.SeriesId, userId, ct);

    private bool CanModerate(Event ev) =>
        currentUser.OptionalUserId == ev.OrganizerId || currentUser.IsAdmin;

    private async Task<Event> GetVisibleAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await events.GetByIdAsync(eventId, ct) ?? throw new NotFoundException("Event", eventId);
        if (ev.Status == EventStatus.Draft && currentUser.OptionalUserId != ev.OrganizerId && !currentUser.IsAdmin)
            throw new NotFoundException("Event", eventId);
        return ev;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
