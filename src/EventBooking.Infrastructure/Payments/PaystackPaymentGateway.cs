using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using EventBooking.Domain.Common;
using Microsoft.Extensions.Logging;

namespace EventBooking.Infrastructure.Payments;

/// <summary>
/// Paystack (test mode with an sk_test_ key). Three API calls:
///   POST /transaction/initialize      -> authorization_url (Paystack's hosted checkout page)
///   GET  /transaction/verify/{ref}    -> did it succeed, and for how much?
///   POST /refund                      -> give the money back
/// The HttpClient arrives with BaseAddress and "Authorization: Bearer sk_test_..." already set
/// (see Infrastructure DependencyInjection). Amounts are in kobo: ₦1,500.00 = 150000.
/// </summary>
internal sealed class PaystackPaymentGateway(HttpClient http, ILogger<PaystackPaymentGateway> logger) : IPaymentGateway
{
    public string Name => PaymentSettings.Paystack;

    public async Task<PaymentInitResult> InitializeAsync(PaymentInitRequest request, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("transaction/initialize", new
        {
            email = request.Email,
            amount = Money.ToMinorUnits(request.Amount),
            currency = request.Currency,
            reference = request.Reference,
            callback_url = request.CallbackUrl
        }, ct);

        var body = await ReadAsync(response, ct);
        if (!response.IsSuccessStatusCode || !IsTrue(body, "status"))
            throw new PaymentProviderException($"Paystack couldn't start the payment: {Message(body)}");

        return new PaymentInitResult(body.GetProperty("data").GetProperty("authorization_url").GetString()!);
    }

    public async Task<PaymentVerification> VerifyAsync(string reference, CancellationToken ct)
    {
        using var response = await http.GetAsync($"transaction/verify/{Uri.EscapeDataString(reference)}", ct);
        var body = await ReadAsync(response, ct);

        if (!response.IsSuccessStatusCode || !IsTrue(body, "status") || !body.TryGetProperty("data", out var data))
            return new PaymentVerification(false, 0, "", Message(body));

        // data.status is "success", "failed", "abandoned", "ongoing"...
        var status = data.GetProperty("status").GetString();
        return new PaymentVerification(
            Succeeded: status == "success",
            AmountMinor: data.GetProperty("amount").GetInt64(),
            Currency: data.GetProperty("currency").GetString() ?? "",
            Message: status == "success" ? null : $"Payment status: {status}.");
    }

    public async Task<RefundResult> RefundAsync(string reference, decimal amount, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("refund", new
        {
            transaction = reference,
            amount = Money.ToMinorUnits(amount)
        }, ct);

        var body = await ReadAsync(response, ct);
        var ok = response.IsSuccessStatusCode && IsTrue(body, "status");
        if (!ok)
            logger.LogWarning("Paystack refund failed for {Reference}: {Message}", reference, Message(body));

        // Paystack accepts the refund and processes it in the background ("pending" -> "processed").
        return new RefundResult(ok, ok ? null : Message(body));
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static bool IsTrue(JsonElement body, string property) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Message(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("message", out var m) ? m.GetString() ?? "unknown error" : "no response";
}

/// <summary>
/// Paystack signs every webhook: header x-paystack-signature = HMAC-SHA512(raw body, secret key), in hex.
/// Anyone can POST to our webhook URL, so without this check a fake "charge.success" could
/// trick us. (We ALSO verify the transaction with Paystack before issuing tickets.)
/// </summary>
public static class PaystackSignature
{
    public static bool IsValid(string secretKey, byte[] rawBody, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
            return false;

        var expected = Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secretKey), rawBody));

        // Constant-time comparison: doesn't leak how many characters matched.
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(signatureHeader.Trim().ToLowerInvariant()));
    }
}
