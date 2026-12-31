using EventBooking.Domain.Common;

namespace EventBooking.Domain.Community;

/// <summary>
/// "Follow" an event (no ticket needed). Belongs to the event's SERIES, so followers carry over
/// to the next edition automatically.
/// </summary>
public sealed class EventFollow
{
    public Guid Id { get; private set; }
    public Guid SeriesId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime FollowedAtUtc { get; private set; }

    private EventFollow() { } // for EF Core

    public static EventFollow Create(Guid seriesId, Guid userId, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        SeriesId = seriesId,
        UserId = userId,
        FollowedAtUtc = nowUtc
    };
}

/// <summary>One message in an event's community chat (shared by every edition of the series).</summary>
public sealed class ChatMessage
{
    public const int MaxLength = 1000;

    public Guid Id { get; private set; }
    public Guid SeriesId { get; private set; }
    /// <summary>The edition the message was written in.</summary>
    public Guid EventId { get; private set; }
    public Guid UserId { get; private set; }
    public string Body { get; private set; } = string.Empty;
    public DateTime SentAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    private ChatMessage() { } // for EF Core

    public static ChatMessage Create(Guid seriesId, Guid eventId, Guid userId, string body, DateTime nowUtc)
    {
        body = body?.Trim() ?? "";
        if (body.Length == 0)
            throw new DomainException("Write a message first.");
        if (body.Length > MaxLength)
            throw new DomainException($"Messages can be at most {MaxLength} characters.");

        return new ChatMessage
        {
            Id = Guid.CreateVersion7(),
            SeriesId = seriesId,
            EventId = eventId,
            UserId = userId,
            Body = body,
            SentAtUtc = nowUtc
        };
    }

    /// <summary>Soft delete: the message shows as "deleted" so replies still make sense.</summary>
    public void Delete(DateTime nowUtc) => DeletedAtUtc ??= nowUtc;
}

/// <summary>
/// An event photo (up to 5 per event). Stored in the database to keep hosting simple;
/// the content type is decided from the file's first bytes, never from what the browser claims.
/// </summary>
public sealed class EventPhoto
{
    public const int MaxPerEvent = 5;
    public const int MaxBytes = 2 * 1024 * 1024;

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public string ContentType { get; private set; } = string.Empty;
    public byte[] Data { get; private set; } = [];
    public int SortOrder { get; private set; }
    public DateTime UploadedAtUtc { get; private set; }

    private EventPhoto() { } // for EF Core

    public static EventPhoto Create(Guid eventId, byte[] data, int sortOrder, DateTime nowUtc)
    {
        if (data is null || data.Length == 0)
            throw new DomainException("The photo is empty.");
        if (data.Length > MaxBytes)
            throw new DomainException("Photos can be at most 2 MB. Try a smaller or compressed image.");

        return new EventPhoto
        {
            Id = Guid.CreateVersion7(),
            EventId = eventId,
            ContentType = DetectContentType(data) ?? throw new DomainException("Upload a JPEG, PNG or WebP image."),
            Data = data,
            SortOrder = sortOrder,
            UploadedAtUtc = nowUtc
        };
    }

    /// <summary>JPEG, PNG or WebP by their magic numbers; null for anything else.</summary>
    public static string? DetectContentType(ReadOnlySpan<byte> d)
    {
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "image/jpeg";
        if (d.Length >= 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 &&
            d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A) return "image/png";
        if (d.Length >= 12 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' &&
            d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P') return "image/webp";
        return null;
    }
}
