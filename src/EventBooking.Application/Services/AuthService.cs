using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Application.DTOs;
using EventBooking.Domain.Common;
using EventBooking.Domain.Users;

namespace EventBooking.Application.Services;

/// <summary>Sign-up and log-in (same approach as the Digital Wallet).</summary>
public sealed class AuthService(
    IUserRepository users, ICommunityRepository community, IUnitOfWork unitOfWork, IPasswordHasher hasher,
    ITokenService tokens, IGoogleTokenValidator google, IEmailSender email, IWalletPassIssuer wallet, TimeProvider time)
{
    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = User.NormalizeEmail(request.Email);
        if (!Enum.TryParse<UserRole>(request.Role, ignoreCase: true, out var role))
            throw new DomainException("Role must be Attendee or Organizer.");

        if (await users.EmailExistsAsync(email, ct))
            throw new ConflictException("An account with this email already exists.");

        var user = User.Register(email, request.FullName, hasher.Hash(request.Password), role, time.GetUtcNow().UtcDateTime);

        // Signed up through a host's referral link? Remember who invited them (unknown codes are ignored).
        if (!string.IsNullOrWhiteSpace(request.ReferralCode) &&
            await community.GetUserByReferralCodeAsync(request.ReferralCode.Trim().ToUpperInvariant(), ct) is { } referrer)
            user.SetReferredBy(referrer.Id);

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
        if (user is null || !user.HasPassword || !hasher.Verify(user.PasswordHash, request.Password))
            throw new AuthenticationFailedException();
        EnsureNotSuspended(user);

        return ToResponse(user);
    }

    // ---------------- Sign in with Google ----------------

    public AuthConfigResponse GetConfig() => new(google.ClientId, wallet.IsEnabled);

    /// <summary>
    /// Google's button gives the browser a signed ID token. We verify it ourselves (signature,
    /// issuer, our client ID, expiry), then log in the matching account - creating it on first use.
    /// An existing email account is linked only when Google says the email is verified.
    /// </summary>
    public async Task<AuthResponse> GoogleAsync(string idToken, CancellationToken ct)
    {
        if (google.ClientId is null)
            throw new DomainException("Google sign-in isn't set up on this server.");

        var identity = await google.ValidateAsync(idToken, ct) ?? throw new AuthenticationFailedException();
        if (!identity.EmailVerified)
            throw new DomainException("Your Google email isn't verified yet. Verify it with Google, or sign up with email.");

        var user = await users.GetByGoogleSubjectAsync(identity.Subject, ct);
        if (user is null)
        {
            var email = User.NormalizeEmail(identity.Email);
            user = await users.GetTrackedByEmailAsync(email, ct);
            if (user is null)
            {
                user = User.RegisterWithGoogle(email, identity.Name ?? "", identity.Subject, time.GetUtcNow().UtcDateTime);
                users.Add(user);
            }
            else
            {
                user.LinkGoogle(identity.Subject); // same verified email: it's the same person
            }

            try { await unitOfWork.CommitAsync(ct); }
            catch (DuplicateKeyException)
            {
                // Two sign-ins at the same moment created the account twice: use the one that won.
                unitOfWork.Clear();
                user = await users.GetByGoogleSubjectAsync(identity.Subject, ct) ?? throw new ConflictException("Please try again.");
            }
        }

        EnsureNotSuspended(user);
        return ToResponse(user);
    }

    // ---------------- Forgot password ----------------

    /// <summary>
    /// Emails a one-time reset link. Always answers the same way, so this form can't be used to
    /// find out who has an account.
    /// </summary>
    public async Task<MessageResponse> ForgotPasswordAsync(string emailAddress, string resetPageUrl, CancellationToken ct)
    {
        const string answer = "If an account exists for that email, we've sent a link to reset the password. Check your inbox (and spam).";

        string normalized;
        try { normalized = User.NormalizeEmail(emailAddress); }
        catch (DomainException) { return new MessageResponse(answer); }

        var user = await users.GetByEmailAsync(normalized, ct);
        if (user is null)
            return new MessageResponse(answer);

        var (token, secret) = PasswordResetToken.Create(user.Id, time.GetUtcNow().UtcDateTime);
        users.AddResetToken(token);
        await unitOfWork.CommitAsync(ct);

        var link = $"{resetPageUrl}?token={Uri.EscapeDataString(secret)}";
        var first = user.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "there";
        var text = $"Hi {first},\n\nSomeone (hopefully you) asked to reset your Bash Event password.\n" +
                   $"Open this link within 30 minutes to choose a new one:\n\n{link}\n\n" +
                   "If you didn't ask for this, ignore this email - your password won't change.\n\nBash Event";
        var html = $"<p>Hi {System.Net.WebUtility.HtmlEncode(first)},</p>" +
                   "<p>Someone (hopefully you) asked to reset your Bash Event password. This link works once, for 30 minutes:</p>" +
                   $"<p><a href=\"{System.Net.WebUtility.HtmlEncode(link)}\" style=\"background:#ff5a5f;color:#fff;padding:12px 20px;border-radius:10px;text-decoration:none;font-weight:bold\">Choose a new password</a></p>" +
                   "<p>If you didn't ask for this, ignore this email - your password won't change.</p><p>Bash Event</p>";

        await email.SendAsync(user.Email, "Reset your Bash Event password", text, html, ct);
        return new MessageResponse(answer);
    }

    /// <summary>Sets the new password and logs the person in. The link then stops working.</summary>
    public async Task<AuthResponse> ResetPasswordAsync(string secret, string newPassword, CancellationToken ct)
    {
        var token = await users.GetResetTokenAsync(PasswordResetToken.Hash(secret), ct)
            ?? throw new DomainException("This reset link is not valid. Ask for a new one.");
        var now = time.GetUtcNow().UtcDateTime;
        token.Use(now);

        var user = await users.GetByIdAsync(token.UserId, ct) ?? throw new DomainException("This reset link is not valid. Ask for a new one.");
        EnsureNotSuspended(user);
        user.ChangePassword(hasher.Hash(newPassword));

        try { await unitOfWork.CommitAsync(ct); }
        catch (ConcurrencyConflictException) { throw new DomainException("This reset link was just used. Ask for a new one."); }

        return ToResponse(user);
    }

    private static void EnsureNotSuspended(User user)
    {
        if (user.IsSuspended)
            throw new ForbiddenException("This account has been suspended. Contact support if you think this is a mistake.");
    }

    private AuthResponse ToResponse(User user)
    {
        var token = tokens.CreateToken(user);
        return new AuthResponse(user.Id, user.Email, user.FullName, user.Role.ToString(), token.AccessToken, token.ExpiresAtUtc);
    }
}
