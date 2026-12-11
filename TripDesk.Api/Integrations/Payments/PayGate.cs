using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TripDesk.Api.Integrations.Payments;

public class PayGateOptions
{
    public string BaseUrl { get; set; } = "";
    public string WebhookUrl { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    public bool SimulateDuplicateWebhooks { get; set; }
}

public record GatewayIntent(string ProviderPaymentId, string ClientSecret);
public record GatewayRefund(bool Success, string? RefundId, string? Error);

public interface IPaymentGateway
{
    string Name { get; }
    Task<GatewayIntent> CreateIntentAsync(decimal amount, string currency, string reference, CancellationToken ct);
    Task<GatewayRefund> RefundAsync(string providerPaymentId, decimal amount, CancellationToken ct);
}

/// <summary>Server-to-server client for the PayGate payment gateway (a Stripe-like test gateway).</summary>
public class PayGateClient(HttpClient http, ILogger<PayGateClient> logger) : IPaymentGateway
{
    public string Name => "PayGate";

    private record IntentResponse(string Id, string ClientSecret);
    private record RefundResponse(string Id, string Status, string? Error);

    public async Task<GatewayIntent> CreateIntentAsync(decimal amount, string currency, string reference, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync("payment-intents", new { amount, currency, reference }, ct);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<IntentResponse>(ct) ?? throw new InvalidOperationException("Empty gateway response.");
        return new GatewayIntent(body.Id, body.ClientSecret);
    }

    public async Task<GatewayRefund> RefundAsync(string providerPaymentId, decimal amount, CancellationToken ct)
    {
        try
        {
            using var res = await http.PostAsJsonAsync("refunds", new { paymentIntentId = providerPaymentId, amount }, ct);
            var body = await res.Content.ReadFromJsonAsync<RefundResponse>(ct);
            return res.IsSuccessStatusCode && body?.Status == "succeeded"
                ? new GatewayRefund(true, body.Id, null)
                : new GatewayRefund(false, null, body?.Error ?? $"Gateway returned {(int)res.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Refund call failed for {PaymentId}", providerPaymentId);
            return new GatewayRefund(false, null, "Gateway unreachable");
        }
    }
}

/// <summary>Stripe-style webhook signature: header "t=&lt;unix&gt;,v1=&lt;hex hmac-sha256(secret, t + '.' + body)&gt;".</summary>
public static class WebhookSignature
{
    public static string Create(string payload, string secret, DateTimeOffset now)
    {
        var t = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return $"t={t},v1={Compute(t, payload, secret)}";
    }

    public static bool Verify(string payload, string? header, string secret, DateTimeOffset now, TimeSpan tolerance)
    {
        if (string.IsNullOrWhiteSpace(header)) return false;
        var parts = header.Split(',', StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => p[1]);
        if (!parts.TryGetValue("t", out var t) || !parts.TryGetValue("v1", out var sig)) return false;
        if (!long.TryParse(t, out var unix) || (now - DateTimeOffset.FromUnixTimeSeconds(unix)).Duration() > tolerance) return false;

        var expected = Encoding.ASCII.GetBytes(Compute(t, payload, secret));
        var actual = Encoding.ASCII.GetBytes(sig);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string Compute(string t, string payload, string secret)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{t}.{payload}"));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
