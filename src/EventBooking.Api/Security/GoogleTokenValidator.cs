using EventBooking.Application.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace EventBooking.Api.Security;

/// <summary>"Google" section: the OAuth client ID from Google Cloud Console (APIs &amp; Services → Credentials).</summary>
public sealed class GoogleSettings
{
    public string? ClientId { get; set; }
}

/// <summary>
/// Verifies Google ID tokens without extra packages: Google's signing keys come from its OpenID
/// configuration (cached and refreshed automatically), then the token's signature, issuer,
/// audience (OUR client ID - so a token made for another app is refused) and expiry are checked.
/// </summary>
public sealed class GoogleTokenValidator : IGoogleTokenValidator
{
    private const string MetadataUrl = "https://accounts.google.com/.well-known/openid-configuration";
    private static readonly string[] Issuers = ["https://accounts.google.com", "accounts.google.com"];

    private readonly ConfigurationManager<OpenIdConnectConfiguration> _metadata =
        new(MetadataUrl, new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever { RequireHttps = true });
    private readonly JsonWebTokenHandler _handler = new();
    private readonly ILogger<GoogleTokenValidator> _logger;

    public GoogleTokenValidator(GoogleSettings settings, ILogger<GoogleTokenValidator> logger)
    {
        ClientId = string.IsNullOrWhiteSpace(settings.ClientId) ? null : settings.ClientId.Trim();
        _logger = logger;
    }

    public string? ClientId { get; }

    public async Task<GoogleIdentity?> ValidateAsync(string idToken, CancellationToken ct)
    {
        if (ClientId is null || string.IsNullOrWhiteSpace(idToken))
            return null;

        var config = await _metadata.GetConfigurationAsync(ct);
        var result = await _handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuers = Issuers,
            ValidAudience = ClientId,
            IssuerSigningKeys = config.SigningKeys,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2)
        });

        if (!result.IsValid)
        {
            _logger.LogInformation(result.Exception, "Rejected a Google ID token");
            return null;
        }

        var claims = result.Claims;
        string? Get(string name) => claims.TryGetValue(name, out var v) ? v?.ToString() : null;

        var subject = Get("sub");
        var email = Get("email");
        if (string.IsNullOrEmpty(subject) || string.IsNullOrEmpty(email))
            return null;

        var verified = string.Equals(Get("email_verified"), "true", StringComparison.OrdinalIgnoreCase);
        return new GoogleIdentity(subject, email, verified, Get("name"));
    }
}
