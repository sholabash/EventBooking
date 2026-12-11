using System.Collections.Concurrent;
using EventBooking.Application.Abstractions;
using EventBooking.Domain.Common;

namespace EventBooking.Infrastructure.Payments;

/// <summary>
/// Remembers simulated payments in memory (lost when the API restarts - fine for a demo).
/// Registered as a singleton so every request sees the same payments.
/// </summary>
public sealed class SimulatedPaymentStore
{
    private readonly ConcurrentDictionary<string, SimulatedPayment> _payments = new();

    internal void Start(string reference, long amountMinor, string currency) =>
        _payments[reference] = new SimulatedPayment(amountMinor, currency, "Pending");

    /// <summary>Called by the demo checkout page's "Pay" or "Fail" button.</summary>
    public bool Complete(string reference, bool succeed)
    {
        if (!_payments.TryGetValue(reference, out var payment) || payment.Status != "Pending")
            return false;
        _payments[reference] = payment with { Status = succeed ? "Paid" : "Failed" };
        return true;
    }

    public SimulatedPayment? Get(string reference) => _payments.GetValueOrDefault(reference);

    internal bool Refund(string reference)
    {
        if (!_payments.TryGetValue(reference, out var payment) || payment.Status != "Paid")
            return false;
        _payments[reference] = payment with { Status = "Refunded" };
        return true;
    }
}

public sealed record SimulatedPayment(long AmountMinor, string Currency, string Status);

/// <summary>
/// A pretend payment provider: works with no account and no internet. The "checkout page" is the
/// web app's /pay/simulated page, where you choose Pay or Fail. Same flow as Paystack:
/// initialize -> buyer pays on the provider's page -> callback -> we VERIFY with the provider.
/// </summary>
internal sealed class SimulatedPaymentGateway(SimulatedPaymentStore store) : IPaymentGateway
{
    public string Name => PaymentSettings.Simulated;

    public Task<PaymentInitResult> InitializeAsync(PaymentInitRequest request, CancellationToken ct)
    {
        store.Start(request.Reference, Money.ToMinorUnits(request.Amount), request.Currency);

        // The demo checkout page lives on the same website as the callback page.
        var site = new Uri(request.CallbackUrl).GetLeftPart(UriPartial.Authority);
        var url = $"{site}/pay/simulated?reference={Uri.EscapeDataString(request.Reference)}" +
                  $"&amount={request.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}" +
                  $"&currency={request.Currency}&callback={Uri.EscapeDataString(request.CallbackUrl)}";

        return Task.FromResult(new PaymentInitResult(url));
    }

    public Task<PaymentVerification> VerifyAsync(string reference, CancellationToken ct)
    {
        var payment = store.Get(reference);
        var result = payment switch
        {
            null => new PaymentVerification(false, 0, "", "Payment not found (the API may have restarted)."),
            { Status: "Paid" } => new PaymentVerification(true, payment.AmountMinor, payment.Currency, null),
            { Status: "Failed" } => new PaymentVerification(false, payment.AmountMinor, payment.Currency, "The payment was declined."),
            _ => new PaymentVerification(false, payment.AmountMinor, payment.Currency, "The payment hasn't been completed yet.")
        };
        return Task.FromResult(result);
    }

    public Task<RefundResult> RefundAsync(string reference, decimal amount, CancellationToken ct) =>
        Task.FromResult(store.Refund(reference)
            ? new RefundResult(true, null)
            : new RefundResult(false, "Nothing to refund for this payment."));
}
