namespace EventBooking.Application.Abstractions;

/// <summary>What we send to the provider to start a payment.</summary>
public sealed record PaymentInitRequest(string Reference, string Email, decimal Amount, string Currency, string CallbackUrl);

/// <summary>Where to send the buyer to pay (Paystack's hosted page, or our simulated page).</summary>
public sealed record PaymentInitResult(string AuthorizationUrl);

/// <summary>
/// The provider's answer to "did this payment really succeed?". We check Succeeded AND that the
/// amount and currency match the order - a tampered or partial payment must not issue tickets.
/// </summary>
public sealed record PaymentVerification(bool Succeeded, long AmountMinor, string Currency, string? Message);

public sealed record RefundResult(bool Succeeded, string? Message);

/// <summary>
/// A payment provider. Two implementations live in Infrastructure:
///  - SimulatedPaymentGateway: no account needed; a demo page lets you choose Pay or Fail.
///  - PaystackPaymentGateway: real Paystack test mode (needs Paystack:SecretKey).
/// "Payments:Provider" in configuration picks one. Nothing else in the app knows which.
/// </summary>
public interface IPaymentGateway
{
    string Name { get; }
    Task<PaymentInitResult> InitializeAsync(PaymentInitRequest request, CancellationToken ct);
    Task<PaymentVerification> VerifyAsync(string reference, CancellationToken ct);
    Task<RefundResult> RefundAsync(string reference, decimal amount, CancellationToken ct);
}
