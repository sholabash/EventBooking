using EventBooking.Application.DTOs;
using EventBooking.Application.Services;
using EventBooking.Infrastructure.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventBooking.Api.Controllers;

[ApiController]
[Route("api/payments")]
public sealed class PaymentsController(
    OrderService orders, PaymentSettings settings, SimulatedPaymentStore simulated, ILogger<PaymentsController> logger)
    : ControllerBase
{
    /// <summary>
    /// The callback page calls this after the buyer returns from the checkout page.
    /// We never trust "?status=success" in the URL - the service asks the provider directly.
    /// </summary>
    [HttpPost("verify")]
    [Authorize]
    public Task<PaymentResultResponse> Verify(VerifyPaymentRequest request, CancellationToken ct) =>
        orders.ConfirmPaymentAsync(request.Reference, ct);

    /// <summary>
    /// Paystack calls this server-to-server when a payment succeeds - even if the buyer closed
    /// their browser before the callback page loaded. Needs a public URL (e.g. after deployment).
    /// </summary>
    [HttpPost("paystack/webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> PaystackWebhook(CancellationToken ct)
    {
        if (!settings.UsesPaystack)
            return NotFound();

        // Read the RAW bytes: the signature is computed over the exact body Paystack sent.
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var raw = buffer.ToArray();

        if (!PaystackSignature.IsValid(settings.PaystackSecretKey!, raw, Request.Headers["x-paystack-signature"]))
        {
            logger.LogWarning("Rejected a Paystack webhook with an invalid signature");
            return Unauthorized();
        }

        using var json = System.Text.Json.JsonDocument.Parse(raw);
        var root = json.RootElement;
        if (root.GetProperty("event").GetString() == "charge.success" &&
            root.GetProperty("data").GetProperty("reference").GetString() is { } reference)
        {
            try
            {
                await orders.ConfirmPaymentAsync(reference, ct);
            }
            catch (Exception ex)
            {
                // Still answer 200: Paystack retries non-200s, and the callback page will confirm anyway.
                logger.LogError(ex, "Webhook could not confirm payment {Reference}", reference);
            }
        }

        return Ok();
    }

    /// <summary>
    /// DEMO ONLY (Payments:Provider = Simulated): the simulated checkout page's Pay/Fail buttons.
    /// Returns 404 when real Paystack is configured, so it can't be abused in production.
    /// </summary>
    [HttpPost("simulated/{reference}")]
    [Authorize]
    public IActionResult CompleteSimulated(string reference, [FromQuery] bool succeed = true)
    {
        if (settings.UsesPaystack)
            return NotFound();

        return simulated.Complete(reference, succeed)
            ? NoContent()
            : NotFound(new { message = "No pending simulated payment with that reference." });
    }
}
