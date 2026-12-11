using Microsoft.AspNetCore.Identity;
using IPasswordHasher = EventBooking.Application.Abstractions.IPasswordHasher;

namespace EventBooking.Infrastructure.Security;

/// <summary>Wraps ASP.NET Core Identity's PBKDF2 hasher (salted, slow on purpose).</summary>
internal sealed class PasswordHasher : IPasswordHasher
{
    private readonly PasswordHasher<object> _inner = new();
    private static readonly object User = new();

    public string Hash(string password) => _inner.HashPassword(User, password);

    public bool Verify(string hash, string password) =>
        _inner.VerifyHashedPassword(User, hash, password) != PasswordVerificationResult.Failed;
}
