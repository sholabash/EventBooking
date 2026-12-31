using System.Security.Claims;
using System.Text;
using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Users;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EventBooking.Api.Security;

/// <summary>"Jwt" section of configuration.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public string Issuer { get; set; } = "EventBooking";
    public string Audience { get; set; } = "EventBooking.Clients";
    public string Key { get; set; } = string.Empty;
    public int ExpiryMinutes { get; set; } = 120;

    public void Validate()
    {
        if (Encoding.UTF8.GetByteCount(Key) < 32)
            throw new InvalidOperationException(
                "Jwt:Key is missing or shorter than 32 characters. Run: " +
                "dotnet user-secrets set \"Jwt:Key\" \"<a long random value>\" --project src/EventBooking.Api");
    }
}

/// <summary>Names used in [Authorize] attributes and token claims.</summary>
public static class AuthPolicies
{
    public const string Organizer = "organizer";
    public const string Admin = "admin";
    public const string RoleClaim = "role";
}

public static class RateLimitPolicies
{
    public const string Auth = "auth";
    public const string Partner = "partner";
}

public static class CorsPolicies
{
    public const string WebApp = "web-app";
}

/// <summary>Creates the signed token. It carries the user ID ("sub") and role ("Attendee"/"Organizer"/"Admin").</summary>
public sealed class JwtTokenService(JwtOptions options, TimeProvider time) : ITokenService
{
    private readonly JsonWebTokenHandler _handler = new();

    public AuthToken CreateToken(User user)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(options.ExpiryMinutes);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(AuthPolicies.RoleClaim, user.Role.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
            ]),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Key)), SecurityAlgorithms.HmacSha256)
        };

        return new AuthToken(_handler.CreateToken(descriptor), expires);
    }
}

/// <summary>Reads the caller from the validated token of the current request.</summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid? OptionalUserId =>
        Guid.TryParse(accessor.HttpContext?.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var id) ? id : null;

    public Guid UserId => OptionalUserId ?? throw new AuthenticationFailedException();

    public bool IsAdmin => accessor.HttpContext?.User.FindFirst(AuthPolicies.RoleClaim)?.Value == nameof(UserRole.Admin);
}
