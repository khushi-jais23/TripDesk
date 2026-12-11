using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TripDesk.Api.Common;
using TripDesk.Api.Contracts;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;
using TripDesk.Api.Integrations.Payments;

namespace TripDesk.Api.Services;

public record WebhookData(string PaymentIntentId, decimal Amount, string Currency, string? Reference, string? FailureReason);
public record WebhookEvent(string Id, string Type, long Created, WebhookData Data);

public class PaymentService(
    AppDbContext db, IPaymentGateway gateway, BookingService bookings,
    IOptions<PayGateOptions> options, TimeProvider clock, ILogger<PaymentService> logger)
{
    public const string ChargeUrl = "/mock-gateway/charge";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Creates (or reuses) a payment intent for a booking the user owns.</summary>
    public async Task<StartPaymentResponse> StartAsync(int bookingId, int userId, string actor, CancellationToken ct)
    {
        var b = await db.Bookings.Include(x => x.Payments).FirstOrDefaultAsync(x => x.Id == bookingId && x.UserId == userId, ct)
            ?? throw AppException.NotFound("Booking");
        if (b.Status is not (BookingStatus.PendingPayment or BookingStatus.PaymentFailed))
            throw AppException.Conflict("NOT_PAYABLE", $"A booking with status {b.Status} cannot be paid.");

        var pending = b.Payments.FirstOrDefault(p => p.Status == PaymentStatus.Pending);
        if (pending is not null)
            return new StartPaymentResponse(pending.Id, pending.ClientSecret, pending.Amount, pending.Currency, ChargeUrl);

        var intent = await gateway.CreateIntentAsync(b.TotalAmount, b.Currency, b.Reference, ct);
        var payment = new Payment
        {
            Provider = gateway.Name,
            ProviderPaymentId = intent.ProviderPaymentId,
            ClientSecret = intent.ClientSecret,
            Amount = b.TotalAmount,
            Currency = b.Currency,
        };
        b.Payments.Add(payment);
        b.Status = BookingStatus.PendingPayment;
        b.AddActivity("PaymentStarted", $"Payment {payment.ProviderPaymentId} started for {payment.Currency} {payment.Amount:N2}.", actor);
        await db.SaveChangesAsync(ct);

        return new StartPaymentResponse(payment.Id, payment.ClientSecret, payment.Amount, payment.Currency, ChargeUrl);
    }

    /// <summary>
    /// Handles a gateway webhook: verifies the signature, ignores duplicates, checks the amount,
    /// then moves the payment and booking to the right status.
    /// </summary>
    public async Task<string> HandleWebhookAsync(string payload, string? signature, CancellationToken ct)
    {
        if (!WebhookSignature.Verify(payload, signature, options.Value.WebhookSecret, clock.GetUtcNow(), TimeSpan.FromMinutes(5)))
            throw new AppException(400, "INVALID_SIGNATURE", "Webhook signature check failed.");

        WebhookEvent evt;
        try { evt = JsonSerializer.Deserialize<WebhookEvent>(payload, Json) ?? throw new JsonException("empty"); }
        catch (JsonException) { throw AppException.BadRequest("INVALID_PAYLOAD", "Webhook body is not a valid event."); }

        // Fast path for redeliveries; the primary key below still stops two concurrent deliveries.
        if (await db.ProcessedWebhookEvents.AnyAsync(e => e.EventId == evt.Id, ct))
        {
            logger.LogInformation("Duplicate webhook {EventId} ignored", evt.Id);
            return "duplicate";
        }

        db.ProcessedWebhookEvents.Add(new ProcessedWebhookEvent { EventId = evt.Id, Type = evt.Type });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            logger.LogInformation("Duplicate webhook {EventId} ignored", evt.Id);
            return "duplicate";
        }

        var payment = await db.Payments
            .Include(p => p.Booking).ThenInclude(b => b.Passengers)
            .Include(p => p.Booking).ThenInclude(b => b.Payments)
            .FirstOrDefaultAsync(p => p.ProviderPaymentId == evt.Data.PaymentIntentId, ct);
        if (payment is null)
        {
            logger.LogWarning("Webhook {EventId} refers to unknown payment {PaymentId}", evt.Id, evt.Data.PaymentIntentId);
            return "ignored";
        }
        if (payment.Status != PaymentStatus.Pending) return "ignored";

        var b = payment.Booking;
        switch (evt.Type)
        {
            case "payment_intent.succeeded":
                if (evt.Data.Amount != payment.Amount || !evt.Data.Currency.Equals(payment.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    payment.Status = PaymentStatus.Failed;
                    payment.FailureReason = $"Amount mismatch: expected {payment.Currency} {payment.Amount}, got {evt.Data.Currency} {evt.Data.Amount}";
                    b.Status = BookingStatus.NeedsAttention;
                    b.AddActivity("PaymentMismatch", payment.FailureReason, "gateway");
                    await db.SaveChangesAsync(ct);
                    return "mismatch";
                }

                payment.Status = PaymentStatus.Succeeded;
                b.AddActivity("PaymentSucceeded", $"Payment of {payment.Currency} {payment.Amount:N2} received ({payment.ProviderPaymentId}).", "gateway");
                await db.SaveChangesAsync(ct);

                if (b.Status is BookingStatus.PendingPayment or BookingStatus.PaymentFailed)
                {
                    await bookings.ConfirmWithSupplierAsync(b, "system", ct);
                }
                else if (b.Status == BookingStatus.Cancelled)
                {
                    // The customer cancelled while the payment was in flight: give the money back.
                    await bookings.RefundPaymentAsync(b, payment, "booking was already cancelled", "system", ct);
                    await db.SaveChangesAsync(ct);
                }
                return "processed";

            case "payment_intent.payment_failed":
                payment.Status = PaymentStatus.Failed;
                payment.FailureReason = evt.Data.FailureReason ?? "declined";
                if (b.Status == BookingStatus.PendingPayment) b.Status = BookingStatus.PaymentFailed;
                b.AddActivity("PaymentFailed", $"Payment {payment.ProviderPaymentId} failed: {payment.FailureReason}.", "gateway");
                await db.SaveChangesAsync(ct);
                return "processed";

            default:
                return "ignored";
        }
    }
}
