using System.Security.Cryptography;
using System.Text;
using EventBooking.Domain.Common;

namespace EventBooking.Domain.Partners;

/// <summary>
/// A key that lets a partner website read an organizer's events (Partner API).
/// The full key is shown ONCE when created; only its SHA-256 hash is stored, so a database
/// leak doesn't leak working keys. The short prefix lets the organizer tell keys apart.
/// </summary>
public sealed class ApiKey
{
    public const string KeyStart = "be_";
    public const int SecretLength = 32;
    public const int PrefixLength = 11; // "be_" + 8 characters
    public const int MaxActivePerOrganizer = 10;

    public Guid Id { get; private set; }
    public Guid OrganizerId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Prefix { get; private set; } = string.Empty;
    public string KeyHash { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? LastUsedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }

    public bool IsActive => RevokedAtUtc is null;

    private ApiKey() { } // for EF Core

    /// <returns>The stored key and the secret to show the organizer once.</returns>
    public static (ApiKey Key, string Secret) Create(Guid organizerId, string name, DateTime nowUtc)
    {
        name = name?.Trim() ?? "";
        if (name.Length is < 1 or > 60)
            throw new DomainException("Give the key a name (1-60 characters), e.g. the partner's website.");

        const string alphabet = "0123456789abcdefghjkmnpqrstvwxyz";
        var chars = new char[SecretLength];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        var secret = KeyStart + new string(chars);

        var key = new ApiKey
        {
            Id = Guid.CreateVersion7(),
            OrganizerId = organizerId,
            Name = name,
            Prefix = secret[..PrefixLength],
            KeyHash = Hash(secret),
            CreatedAtUtc = nowUtc
        };
        return (key, secret);
    }

    public static string Hash(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret ?? "")));

    public void MarkUsed(DateTime nowUtc) => LastUsedAtUtc = nowUtc;

    public void Revoke(DateTime nowUtc) => RevokedAtUtc ??= nowUtc;
}
