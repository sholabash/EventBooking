using System.Security.Cryptography;
using System.Text;
using EventBooking.Domain.Common;

namespace EventBooking.Domain.Users;

/// <summary>
/// "Forgot password" link. The link carries a random secret; only its SHA-256 hash is stored,
/// so someone reading the database can't use it. Works once, for 30 minutes.
/// </summary>
public sealed class PasswordResetToken
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? UsedAtUtc { get; private set; }

    private PasswordResetToken() { } // for EF Core

    /// <returns>The stored token and the secret to put in the email link.</returns>
    public static (PasswordResetToken Token, string Secret) Create(Guid userId, DateTime nowUtc)
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('='); // URL-safe, 256 bits

        return (new PasswordResetToken
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            TokenHash = Hash(secret),
            CreatedAtUtc = nowUtc,
            ExpiresAtUtc = nowUtc + Lifetime
        }, secret);
    }

    public static string Hash(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret ?? "")));

    public bool IsUsable(DateTime nowUtc) => UsedAtUtc is null && nowUtc < ExpiresAtUtc;

    public void Use(DateTime nowUtc)
    {
        if (!IsUsable(nowUtc))
            throw new DomainException("This reset link has expired or was already used. Ask for a new one.");
        UsedAtUtc = nowUtc;
    }
}
