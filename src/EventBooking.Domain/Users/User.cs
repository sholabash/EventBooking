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

    /// <summary>Host referrals: this user's own code (made the first time they open the referral page).</summary>
    public string? ReferralCode { get; private set; }

    /// <summary>Who referred this user, if they signed up with a referral link.</summary>
    public Guid? ReferredByUserId { get; private set; }

    /// <summary>Google's unique ID for this person ("sub"), once they've signed in with Google.</summary>
    public string? GoogleSubject { get; private set; }

    /// <summary>Set by an admin: a suspended user can't log in.</summary>
    public DateTime? SuspendedAtUtc { get; private set; }

    /// <summary>Admins: when they last opened the activity feed (for the bell's count).</summary>
    public DateTime? ActivitySeenAtUtc { get; private set; }

    public void MarkActivitySeen(DateTime nowUtc) => ActivitySeenAtUtc = nowUtc;
    public bool IsSuspended => SuspendedAtUtc is not null;

    /// <summary>False for accounts made with "Sign in with Google" that never set a password.</summary>
    public bool HasPassword => !string.IsNullOrEmpty(PasswordHash);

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

    public const int ReferralCodeLength = 8;

    public void SetReferralCode(string code)
    {
        if (ReferralCode is not null) return;
        if (string.IsNullOrWhiteSpace(code) || code.Length != ReferralCodeLength)
            throw new DomainException("Invalid referral code.");
        ReferralCode = code;
    }

    /// <summary>Set once, at sign-up. Nobody can refer themselves.</summary>
    public void SetReferredBy(Guid referrerId)
    {
        if (referrerId == Id || ReferredByUserId is not null) return;
        ReferredByUserId = referrerId;
    }

    /// <summary>Everyone can host events. (The role is kept for admins and for what people chose at sign-up.)</summary>
    public bool CanOrganize => true;

    /// <summary>"Sign in with Google" for someone who has no account yet. No password until they set one.</summary>
    public static User RegisterWithGoogle(string email, string fullName, string googleSubject, DateTime nowUtc)
    {
        var name = string.IsNullOrWhiteSpace(fullName) ? email.Split('@')[0] : fullName.Trim();
        if (name.Length > 100) name = name[..100];

        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = NormalizeEmail(email),
            FullName = name,
            PasswordHash = string.Empty,
            Role = UserRole.Attendee,
            CreatedAtUtc = nowUtc
        };
        user.LinkGoogle(googleSubject);
        return user;
    }

    public void LinkGoogle(string googleSubject)
    {
        if (string.IsNullOrWhiteSpace(googleSubject) || googleSubject.Length > 255)
            throw new DomainException("Invalid Google account.");
        if (GoogleSubject is not null && GoogleSubject != googleSubject)
            throw new DomainException("This email is already linked to a different Google account.");
        GoogleSubject = googleSubject;
    }

    /// <summary>New password (from "forgot password"). The hash is made by the caller.</summary>
    public void ChangePassword(string newPasswordHash)
    {
        if (string.IsNullOrWhiteSpace(newPasswordHash))
            throw new DomainException("Password is required.");
        PasswordHash = newPasswordHash;
    }

    /// <summary>Admins can't sign up as admins; the API promotes the emails in "Admin:Emails" at start-up.</summary>
    public void PromoteToAdmin() => Role = UserRole.Admin;

    /// <summary>Admin access taken away: back to a normal account (which can still host events).</summary>
    public void RemoveAdmin()
    {
        if (Role == UserRole.Admin) Role = UserRole.Attendee;
    }

    public void Suspend(DateTime nowUtc) => SuspendedAtUtc ??= nowUtc;

    public void Unsuspend() => SuspendedAtUtc = null;

    public static string NormalizeEmail(string? email)
    {
        var value = email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!MailAddress.TryCreate(value, out var parsed) || parsed.Address != value)
            throw new DomainException("Email address is not valid.");
        return value;
    }
}
