using EventBooking.Application.DTOs;
using EventBooking.Domain.Users;

namespace EventBooking.Application.Abstractions;

/// <summary>Who is calling (read from the JWT).</summary>
public interface ICurrentUser
{
    /// <summary>The logged-in user's ID. Throws 401 if nobody is logged in.</summary>
    Guid UserId { get; }

    /// <summary>The user's ID, or null for anonymous visitors (public pages).</summary>
    Guid? OptionalUserId { get; }

    bool IsAdmin { get; }
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string hash, string password);
}

public interface ITokenService
{
    AuthToken CreateToken(User user);
}

/// <summary>Draws a QR code. Lives in Infrastructure (uses the QRCoder library).</summary>
public interface IQrCodeGenerator
{
    byte[] CreatePng(string text);
}

public interface IUnitOfWork
{
    /// <summary>Saves tracked changes (one INSERT/UPDATE batch, one transaction).</summary>
    Task CommitAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> inside ONE database transaction and commits it.
    /// Needed when we mix atomic inventory statements (which run immediately) with tracked
    /// changes: if anything throws, EVERYTHING is rolled back - no half-held seats.
    /// </summary>
    Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken);

    /// <summary>Forgets every loaded object (used before a retry).</summary>
    void Clear();
}
