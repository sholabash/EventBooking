using EventBooking.Domain.Common;
using EventBooking.Domain.Users;

namespace EventBooking.UnitTests;

/// <summary>Google sign-in, password reset and "everyone can host".</summary>
public class AccountTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EveryAccount_CanHostEvents() =>
        Assert.True(User.Register("fan@example.com", "Ada Fan", "hash", UserRole.Attendee, Now).CanOrganize);

    [Fact]
    public void GoogleAccount_HasNoPassword_UntilOneIsSet()
    {
        var user = User.RegisterWithGoogle("Ada@Gmail.com", "Ada Lovelace", "google-sub-123", Now);

        Assert.Equal("ada@gmail.com", user.Email);
        Assert.Equal("google-sub-123", user.GoogleSubject);
        Assert.False(user.HasPassword);

        user.ChangePassword("new-hash");
        Assert.True(user.HasPassword);
    }

    [Fact]
    public void GoogleLink_CantBeSwappedToAnotherGoogleAccount()
    {
        var user = User.RegisterWithGoogle("ada@gmail.com", "Ada", "sub-1", Now);
        user.LinkGoogle("sub-1"); // same account again is fine
        Assert.Throws<DomainException>(() => user.LinkGoogle("sub-2"));
    }

    [Fact]
    public void ResetToken_StoresOnlyAHash_WorksOnce_AndExpires()
    {
        var (token, secret) = PasswordResetToken.Create(Guid.NewGuid(), Now);

        Assert.Equal(PasswordResetToken.Hash(secret), token.TokenHash);
        Assert.DoesNotContain(secret, token.TokenHash);
        Assert.True(token.IsUsable(Now.AddMinutes(29)));
        Assert.False(token.IsUsable(Now.AddMinutes(31)));

        token.Use(Now.AddMinutes(5));
        Assert.Throws<DomainException>(() => token.Use(Now.AddMinutes(6)));
    }

    [Fact]
    public void ResetSecrets_AreRandom_AndUrlSafe()
    {
        var secrets = Enumerable.Range(0, 100).Select(_ => PasswordResetToken.Create(Guid.NewGuid(), Now).Secret).ToList();
        Assert.Equal(secrets.Count, secrets.Distinct().Count());
        Assert.All(secrets, s => Assert.DoesNotContain(s, c => c is '+' or '/' or '='));
    }
}

/// <summary>Admin powers: admin access, suspension, featured events.</summary>
public class AdminRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Admin_CanBeGivenAndTakenAway()
    {
        var user = User.Register("ada@example.com", "Ada", "hash", UserRole.Attendee, Now);
        user.PromoteToAdmin();
        Assert.Equal(UserRole.Admin, user.Role);
        user.RemoveAdmin();
        Assert.Equal(UserRole.Attendee, user.Role);
        Assert.True(user.CanOrganize); // still hosts events
    }

    [Fact]
    public void Suspension_CanBeLifted()
    {
        var user = User.Register("ada@example.com", "Ada", "hash", UserRole.Attendee, Now);
        user.Suspend(Now);
        Assert.True(user.IsSuspended);
        user.Unsuspend();
        Assert.False(user.IsSuspended);
    }

    [Fact]
    public void Event_CanBeFeatured()
    {
        var ev = EventBooking.Domain.Events.Event.Create(Guid.NewGuid(), "Afrobeats Night", "", "Eko Hotel", "Lagos",
            Now.AddDays(10), Now.AddDays(10).AddHours(4), EventBooking.Domain.Events.SeatingMode.Tiered, Now);
        Assert.False(ev.IsFeatured);
        ev.SetFeatured(true);
        Assert.True(ev.IsFeatured);
    }
}
