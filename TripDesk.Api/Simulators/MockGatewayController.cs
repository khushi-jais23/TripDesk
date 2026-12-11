using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TripDesk.Api.Integrations.Payments;

namespace TripDesk.Api.Simulators;

public class MockIntent
{
    public string Id { get; init; } = "";
    public string ClientSecret { get; init; } = "";
    public decimal Amount { get; init; }
    public string Currency { get; init; } = "INR";
    public string Reference { get; init; } = "";
    public string Status { get; set; } = "requires_payment";
}

/// <summary>
/// Stands in for an external payment gateway ("PayGate"), modelled on Stripe's flow:
/// server creates an intent -> browser sends the card to the gateway (never to our API) ->
/// gateway sends a signed webhook to our API with the result.
///
/// Test cards: 4242 4242 4242 4242 succeeds, 4000 0000 0000 0002 is declined,
/// 4000 0000 0000 9995 fails with insufficient funds.
/// </summary>
[ApiController]
[Route("mock-gateway")]
[ApiExplorerSettings(GroupName = "simulators")]
public class MockGatewayController(IHttpClientFactory httpFactory, IOptions<PayGateOptions> options, ILogger<MockGatewayController> logger) : ControllerBase
{
    private static readonly ConcurrentDictionary<string, MockIntent> Intents = new();

    public record CreateIntentRequest(decimal Amount, string Currency, string Reference);
    public record ChargeRequest(string ClientSecret, string CardNumber, int ExpMonth, int ExpYear, string Cvc);
    public record RefundRequest(string PaymentIntentId, decimal Amount);

    [HttpPost("payment-intents")]
    public IActionResult CreateIntent(CreateIntentRequest req)
    {
        if (req.Amount <= 0) return BadRequest(new { error = "amount_invalid" });
        var id = "pi_" + Guid.NewGuid().ToString("N")[..20];
        var intent = new MockIntent
        {
            Id = id, ClientSecret = $"{id}_secret_{Guid.NewGuid():N}", Amount = req.Amount,
            Currency = req.Currency, Reference = req.Reference,
        };
        Intents[id] = intent;
        return Ok(new { id, clientSecret = intent.ClientSecret });
    }

    /// <summary>Called by the browser with the card details.</summary>
    [HttpPost("charge")]
    public async Task<IActionResult> Charge(ChargeRequest req, CancellationToken ct)
    {
        var intent = Intents.Values.FirstOrDefault(i => i.ClientSecret == req.ClientSecret);
        if (intent is null) return NotFound(new { error = "payment_intent_not_found" });

        lock (intent)
        {
            if (intent.Status != "requires_payment") return Conflict(new { error = "already_processed", status = intent.Status });
            intent.Status = "processing";
        }

        var card = new string((req.CardNumber ?? "").Where(char.IsDigit).ToArray());
        var now = DateTime.UtcNow;
        string? failure = null;
        if (req.ExpYear < now.Year || (req.ExpYear == now.Year && req.ExpMonth < now.Month) || req.ExpMonth is < 1 or > 12) failure = "expired_card";
        else if (req.Cvc is null || req.Cvc.Length is < 3 or > 4) failure = "invalid_cvc";
        else failure = card switch
        {
            "4242424242424242" => null,
            "4000000000000002" => "card_declined",
            "4000000000009995" => "insufficient_funds",
            _ => "unknown_test_card",
        };

        if (failure == "unknown_test_card")
        {
            intent.Status = "requires_payment";
            return BadRequest(new { error = failure, message = "Use one of the PayGate test cards." });
        }

        // A failed intent is finished; the customer retries with a new intent.
        intent.Status = failure is null ? "succeeded" : "failed";
        var evt = new
        {
            id = "evt_" + Guid.NewGuid().ToString("N")[..20],
            type = failure is null ? "payment_intent.succeeded" : "payment_intent.payment_failed",
            created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            data = new { paymentIntentId = intent.Id, amount = intent.Amount, currency = intent.Currency, reference = intent.Reference, failureReason = failure },
        };
        var payload = JsonSerializer.Serialize(evt);

        await SendWebhookAsync(payload, ct);
        // Real gateways sometimes deliver the same event twice; the receiver must handle it.
        if (options.Value.SimulateDuplicateWebhooks) await SendWebhookAsync(payload, ct);

        return Ok(new { status = failure is null ? "succeeded" : "failed", failureReason = failure });
    }

    [HttpPost("refunds")]
    public IActionResult Refund(RefundRequest req)
    {
        if (!Intents.TryGetValue(req.PaymentIntentId, out var intent)) return NotFound(new { status = "failed", error = "payment_intent_not_found" });
        if (intent.Status != "succeeded") return Conflict(new { status = "failed", error = $"cannot_refund_{intent.Status}" });
        if (req.Amount <= 0 || req.Amount > intent.Amount) return BadRequest(new { status = "failed", error = "amount_invalid" });
        intent.Status = "refunded";
        return Ok(new { id = "re_" + Guid.NewGuid().ToString("N")[..20], status = "succeeded" });
    }

    private async Task SendWebhookAsync(string payload, CancellationToken ct)
    {
        var o = options.Value;
        using var msg = new HttpRequestMessage(HttpMethod.Post, o.WebhookUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        msg.Headers.Add("PayGate-Signature", WebhookSignature.Create(payload, o.WebhookSecret, DateTimeOffset.UtcNow));
        try
        {
            using var res = await httpFactory.CreateClient("webhooks").SendAsync(msg, ct);
            logger.LogInformation("Webhook delivered: {Status}", (int)res.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Webhook delivery failed");
        }
    }
}
