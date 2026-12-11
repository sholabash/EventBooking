using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Users;

namespace EventBooking.Application.Services;

/// <summary>Sign-up and log-in (same approach as the Digital Wallet).</summary>
public sealed class AuthService(
    IUserRepository users, IUnitOfWork unitOfWork, IPasswordHasher hasher, ITokenService tokens, TimeProvider time)
{
    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = User.NormalizeEmail(request.Email);
        if (!Enum.TryParse<UserRole>(request.Role, ignoreCase: true, out var role))
            throw new DomainException("Role must be Attendee or Organizer.");

        if (await users.EmailExistsAsync(email, ct))
            throw new ConflictException("An account with this email already exists.");

        var user = User.Register(email, request.FullName, hasher.Hash(request.Password), role, time.GetUtcNow().UtcDateTime);
        users.Add(user);

        try
        {
            await unitOfWork.CommitAsync(ct);
        }
        catch (DuplicateKeyException ex)
        {
            throw new ConflictException("An account with this email already exists.", ex);
        }

        return ToResponse(user);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        User? user;
        try
        {
            user = await users.GetByEmailAsync(User.NormalizeEmail(request.Email), ct);
        }
        catch (DomainException)
        {
            throw new AuthenticationFailedException();
        }

        // Same message for "no account" and "wrong password": the form can't be used to find accounts.
        if (user is null || !hasher.Verify(user.PasswordHash, request.Password))
            throw new AuthenticationFailedException();

        return ToResponse(user);
    }

    private AuthResponse ToResponse(User user)
    {
        var token = tokens.CreateToken(user);
        return new AuthResponse(user.Id, user.Email, user.FullName, user.Role.ToString(), token.AccessToken, token.ExpiresAtUtc);
    }
}
