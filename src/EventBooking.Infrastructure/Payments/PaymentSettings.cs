namespace EventBooking.Infrastructure.Payments;

/// <summary>"Payments" section of configuration.</summary>
public sealed class PaymentSettings
{
    public const string Simulated = "Simulated";
    public const string Paystack = "Paystack";

    /// <summary>"Simulated" (default, no account needed) or "Paystack".</summary>
    public string Provider { get; set; } = Simulated;

    /// <summary>Paystack secret key, sk_test_... Keep it in user-secrets, never in appsettings.json.</summary>
    public string? PaystackSecretKey { get; set; }

    public string PaystackBaseUrl { get; set; } = "https://api.paystack.co/";

    public bool UsesPaystack => string.Equals(Provider, Paystack, StringComparison.OrdinalIgnoreCase);

    public void Validate()
    {
        if (!UsesPaystack && !string.Equals(Provider, Simulated, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Payments:Provider must be 'Simulated' or 'Paystack'.");

        if (UsesPaystack && (string.IsNullOrWhiteSpace(PaystackSecretKey) || !PaystackSecretKey.StartsWith("sk_", StringComparison.Ordinal)))
            throw new InvalidOperationException(
                "Payments:Provider is Paystack but Payments:PaystackSecretKey is missing. Set it with: " +
                "dotnet user-secrets set \"Payments:PaystackSecretKey\" \"sk_test_...\"");
    }
}
