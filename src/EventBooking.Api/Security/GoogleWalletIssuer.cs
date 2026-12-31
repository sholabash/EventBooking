using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EventBooking.Application.Abstractions;

namespace EventBooking.Api.Security;

/// <summary>
/// Google Wallet settings. All three come from the Google Pay &amp; Wallet Console and a Google Cloud
/// service account. Keep the private key out of appsettings: set it as the environment variable
/// GoogleWallet__PrivateKey on the server.
/// </summary>
public sealed class GoogleWalletSettings
{
    /// <summary>The issuer ID shown in the Google Pay &amp; Wallet Console.</summary>
    public string? IssuerId { get; set; }

    /// <summary>The service account's email, e.g. wallet@project.iam.gserviceaccount.com.</summary>
    public string? ServiceAccountEmail { get; set; }

    /// <summary>The service account's private key: the "private_key" value from its JSON key file (PEM).</summary>
    public string? PrivateKey { get; set; }

    /// <summary>Sites allowed to show the Save button (the website's address).</summary>
    public string[] Origins { get; set; } = [];

    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(IssuerId) && !string.IsNullOrWhiteSpace(ServiceAccountEmail) && !string.IsNullOrWhiteSpace(PrivateKey);
}

/// <summary>
/// Builds "Save to Google Wallet" links. The link carries a signed JWT that contains the event
/// (an event ticket class) and the ticket (an event ticket object, with the QR code); Google creates
/// them when the user taps Save, so no extra API calls are needed. The QR holds the same code the
/// door scanner checks, so a pass for a resold or void ticket is simply rejected at the door.
/// </summary>
public sealed class GoogleWalletIssuer : IWalletPassIssuer, IDisposable
{
    private readonly GoogleWalletSettings _settings;
    private readonly RSA? _key;

    public GoogleWalletIssuer(GoogleWalletSettings settings, ILogger<GoogleWalletIssuer> logger)
    {
        _settings = settings;
        if (!settings.IsComplete)
            return;
        try
        {
            _key = RSA.Create();
            // Environment variables often store the key with literal "\n"s.
            _key.ImportFromPem(settings.PrivateKey!.Replace("\\n", "\n"));
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            logger.LogError("Google Wallet is off: GoogleWallet:PrivateKey is not a valid PEM private key.");
            _key?.Dispose();
            _key = null;
        }
    }

    public bool IsEnabled => _key is not null;

    public string CreateSaveUrl(WalletTicket t)
    {
        if (_key is null)
            throw new InvalidOperationException("Google Wallet is not configured.");

        var issuer = _settings.IssuerId!;
        var classId = $"{issuer}.bashevent-{t.EventId:N}";
        var objectId = $"{issuer}.ticket-{t.TicketId:N}";

        static object Text(string value) => new { defaultValue = new { language = "en-GB", value } };

        var ticketClass = new Dictionary<string, object?>
        {
            ["id"] = classId,
            ["issuerName"] = "Bash Event",
            ["reviewStatus"] = "UNDER_REVIEW",
            ["eventName"] = Text(t.EventTitle),
            ["venue"] = new { name = Text(t.Venue), address = Text($"{t.Venue}, {t.City}") },
            ["dateTime"] = new { start = Iso(t.StartsAtUtc), end = Iso(t.EndsAtUtc) },
            ["hexBackgroundColor"] = "#15172B"
        };

        var ticketObject = new Dictionary<string, object?>
        {
            ["id"] = objectId,
            ["classId"] = classId,
            ["state"] = "ACTIVE",
            ["ticketHolderName"] = string.IsNullOrWhiteSpace(t.HolderName) ? null : t.HolderName,
            ["ticketType"] = Text(t.TierName),
            ["barcode"] = new { type = "QR_CODE", value = t.Code, alternateText = t.Code[^Math.Min(4, t.Code.Length)..] },
            ["hexBackgroundColor"] = "#15172B"
        };
        if (t.SeatLabel is { Length: > 0 } seat)
            ticketObject["seatInfo"] = new { seat = Text(seat) };

        var claims = new Dictionary<string, object?>
        {
            ["iss"] = _settings.ServiceAccountEmail,
            ["aud"] = "google",
            ["typ"] = "savetowallet",
            ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["origins"] = _settings.Origins,
            ["payload"] = new
            {
                eventTicketClasses = new[] { ticketClass },
                eventTicketObjects = new[] { ticketObject }
            }
        };

        var json = new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims, json));
        var signature = Base64Url(_key.SignData(Encoding.ASCII.GetBytes($"{header}.{body}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        return $"https://pay.google.com/gp/v/save/{header}.{body}.{signature}";
    }

    public void Dispose() => _key?.Dispose();

    private static string Iso(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
