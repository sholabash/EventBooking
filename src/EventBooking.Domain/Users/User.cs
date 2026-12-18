using System.Net.Mail;
using EventBooking.Domain.Common;

namespace EventBooking.Domain.Users;

/// <summary>Anyone with an account. The password is stored only as a one-way hash.</summary>
public sealed class User
{
    public Guid Id { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string FullName { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public UserRole Role { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private User() { } // for EF Core

    /// <summary>People choose Attendee or Organizer when signing up. Admin can't be chosen.</summary>
    public static User Register(string email, string fullName, string passwordHash, UserRole role, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(fullName) || fullName.Trim().Length > 100)
            throw new DomainException("Full name is required (max 100 characters).");
        if (role == UserRole.Admin || !Enum.IsDefined(role))
            throw new DomainException("You can sign up as an Attendee or an Organizer.");

        return new User
        {
            Id = Guid.CreateVersion7(),
            Email = NormalizeEmail(email),
            FullName = fullName.Trim(),
            PasswordHash = passwordHash,
            Role = role,
            CreatedAtUtc = nowUtc
        };
    }

    public bool CanOrganize => Role is UserRole.Organizer or UserRole.Admin;

    /// <summary>Admins can't sign up as admins; the API promotes the emails in "Admin:Emails" at start-up.</summary>
    public void PromoteToAdmin() => Role = UserRole.Admin;

    public static string NormalizeEmail(string? email)
    {
        var value = email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!MailAddress.TryCreate(value, out var parsed) || parsed.Address != value)
            throw new DomainException("Email address is not valid.");
        return value;
    }
}
