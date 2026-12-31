using System.Security.Cryptography;
using System.Text;
using EventBooking.Domain.Common;

namespace EventBooking.Domain.Events;

/// <summary>
/// A door-team link: the host sends it to a helper ("Gate 1 - Tunde"), who opens it on their
/// phone and scans tickets for THIS event only - no account needed. The link can't see sales,
/// emails or anything else. Only a SHA-256 hash of the secret is stored, so the full link is
/// shown once; the host can switch a link off at any time, and links stop working 12 hours
/// after the event ends.
/// </summary>
public sealed class ScannerLink
{
    public const int TokenLength = 26;
    public const int MaxActivePerEvent = 20;
    public static readonly TimeSpan GraceAfterEnd = TimeSpan.FromHours(12);

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public int ScanCount { get; private set; }
    public DateTime? LastScanAtUtc { get; private set; }

    private ScannerLink() { } // for EF Core

    /// <returns>The stored link and the secret token to put in the URL (shown once).</returns>
    public static (ScannerLink Link, string Token) Create(Event ev, string name, DateTime nowUtc)
    {
        if (ev.Status == EventStatus.Cancelled)
            throw new DomainException("This event is cancelled.");
        if (ev.EndsAtUtc + GraceAfterEnd <= nowUtc)
            throw new DomainException("This event is over.");

        name = name?.Trim() ?? "";
        if (name.Length is < 1 or > 40)
            throw new DomainException("Give the link a name (1-40 characters), e.g. \"Gate 1 - Tunde\".");

        const string alphabet = "0123456789abcdefghjkmnpqrstvwxyz"; // no i, l, o, u: easy to read out
        var chars = new char[TokenLength];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        var token = new string(chars);

        var link = new ScannerLink
        {
            Id = Guid.CreateVersion7(),
            EventId = ev.Id,
            Name = name,
            TokenHash = Hash(token),
            CreatedAtUtc = nowUtc
        };
        return (link, token);
    }

    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token?.Trim().ToLowerInvariant() ?? "")));

    public bool IsActive => RevokedAtUtc is null;

    /// <summary>Usable right now for this event? (not switched off, event not cancelled, not long over)</summary>
    public bool WorksFor(Event ev, DateTime nowUtc) =>
        IsActive && ev.Id == EventId && ev.Status != EventStatus.Cancelled && nowUtc < ev.EndsAtUtc + GraceAfterEnd;

    public void Revoke(DateTime nowUtc) => RevokedAtUtc ??= nowUtc;
}
