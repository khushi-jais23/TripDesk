using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TripDesk.Api.Common;
using TripDesk.Api.Contracts;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;
using TripDesk.Api.Integrations.Payments;
using TripDesk.Api.Integrations.Supplier;
using TripDesk.Api.Services;
using Xunit;

namespace TripDesk.Tests;

public class FakeSupplier : ISupplierClient
{
    public decimal CurrentFare { get; set; } = 5000m;
    public Func<SupplierBookingResult>? OnBook { get; set; }
    public int BookCalls { get; private set; }
    public string Code => "FAKE";

    private FlightOffer Offer => new("OFF-1", Code, "TestAir", "TA 101", "DEL", "BOM",
        DateTime.UtcNow.AddDays(10), DateTime.UtcNow.AddDays(10).AddHours(2), 120, 0, CurrentFare, "INR", 9);

    public Task<IReadOnlyList<FlightOffer>> SearchAsync(FlightSearch q, string c, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FlightOffer>>([Offer]);
    public Task<PriceQuote?> PriceAsync(string offerId, string c, CancellationToken ct) =>
        Task.FromResult<PriceQuote?>(offerId == "OFF-1" ? new PriceQuote(Offer, true) : null);
    public Task<SupplierBookingResult> BookAsync(SupplierBookingRequest r, string c, CancellationToken ct)
    {
        BookCalls++;
        return Task.FromResult(OnBook?.Invoke() ?? new SupplierBookingResult(true, "PNR123", null, null));
    }
    public Task CancelAsync(string pnr, string c, CancellationToken ct) => Task.CompletedTask;
}

public class FakeGateway : IPaymentGateway
{
    public int Refunds { get; private set; }
    public string Name => "FakeGate";
    public Task<GatewayIntent> CreateIntentAsync(decimal amount, string currency, string reference, CancellationToken ct) =>
        Task.FromResult(new GatewayIntent("pi_" + Guid.NewGuid().ToString("N")[..10], "secret"));
    public Task<GatewayRefund> RefundAsync(string id, decimal amount, CancellationToken ct)
    {
        Refunds++;
        return Task.FromResult(new GatewayRefund(true, "re_1", null));
    }
}

public sealed class BookingFlowTests : IDisposable
{
    private const string Secret = "whsec_test";
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly AppDbContext _db;
    private readonly FakeSupplier _supplier = new();
    private readonly FakeGateway _gateway = new();
    private readonly BookingService _bookings;
    private readonly PaymentService _payments;
    private readonly int _userId;

    public BookingFlowTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        var user = new User { Email = "t@test.local", FullName = "Test User" };
        _db.Users.Add(user);
        _db.SaveChanges();
        _userId = user.Id;

        _bookings = new BookingService(_db, _supplier, _gateway, NullLogger<BookingService>.Instance);
        _payments = new PaymentService(_db, _gateway, _bookings,
            Options.Create(new PayGateOptions { WebhookSecret = Secret }), TimeProvider.System, NullLogger<PaymentService>.Instance);
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private static CreateBookingRequest Request(decimal fare) => new(
        "OFF-1", fare, "a@b.com", "+910000000000", [new PassengerInput("Riya", "Sharma", new DateOnly(1998, 4, 12))]);

    private async Task<string> SendWebhook(string eventId, string type, string paymentIntentId, decimal amount)
    {
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId, type, created = 0,
            data = new { paymentIntentId, amount, currency = "INR", reference = "x", failureReason = type.EndsWith("failed") ? "card_declined" : null },
        });
        return await _payments.HandleWebhookAsync(payload, WebhookSignature.Create(payload, Secret, DateTimeOffset.UtcNow), default);
    }

    private async Task<(int BookingId, string IntentId)> BookAndStartPayment()
    {
        var (booking, _) = await _bookings.CreateAsync(_userId, Request(5000m), Guid.NewGuid().ToString(), "test", default);
        await _payments.StartAsync(booking.Summary.Id, _userId, "test", default);
        var intent = await _db.Payments.Where(p => p.BookingId == booking.Summary.Id).Select(p => p.ProviderPaymentId).SingleAsync();
        return (booking.Summary.Id, intent);
    }

    [Fact]
    public async Task Same_idempotency_key_returns_the_same_booking()
    {
        var (first, created1) = await _bookings.CreateAsync(_userId, Request(5000m), "key-1", "test", default);
        var (second, created2) = await _bookings.CreateAsync(_userId, Request(5000m), "key-1", "test", default);

        Assert.True(created1);
        Assert.False(created2);
        Assert.Equal(first.Summary.Id, second.Summary.Id);
        Assert.Equal(1, await _db.Bookings.CountAsync());
    }

    [Fact]
    public async Task Price_change_is_rejected_with_the_new_fare()
    {
        _supplier.CurrentFare = 5300m;
        var ex = await Assert.ThrowsAsync<AppException>(() => _bookings.CreateAsync(_userId, Request(5000m), "key-2", "test", default));

        Assert.Equal("PRICE_CHANGED", ex.Code);
        Assert.Equal(5300m, ex.Extensions["newFare"]);
        Assert.Equal(0, await _db.Bookings.CountAsync());
    }

    [Fact]
    public async Task Successful_payment_confirms_with_supplier_and_duplicate_webhook_is_ignored()
    {
        var (id, intent) = await BookAndStartPayment();

        Assert.Equal("processed", await SendWebhook("evt_1", "payment_intent.succeeded", intent, 5000m));
        Assert.Equal("duplicate", await SendWebhook("evt_1", "payment_intent.succeeded", intent, 5000m));

        var b = await _db.Bookings.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(BookingStatus.Confirmed, b.Status);
        Assert.Equal("PNR123", b.SupplierPnr);
        Assert.Equal(1, _supplier.BookCalls);
    }

    [Fact]
    public async Task Webhook_with_bad_signature_is_rejected()
    {
        var ex = await Assert.ThrowsAsync<AppException>(() => _payments.HandleWebhookAsync("{}", "t=1,v1=bad", default));
        Assert.Equal("INVALID_SIGNATURE", ex.Code);
    }

    [Fact]
    public async Task Amount_mismatch_does_not_confirm_the_booking()
    {
        var (id, intent) = await BookAndStartPayment();
        Assert.Equal("mismatch", await SendWebhook("evt_2", "payment_intent.succeeded", intent, 1m));

        var b = await _db.Bookings.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(BookingStatus.NeedsAttention, b.Status);
        Assert.Equal(0, _supplier.BookCalls);
    }

    [Fact]
    public async Task Supplier_rejection_refunds_the_payment()
    {
        _supplier.OnBook = () => new SupplierBookingResult(false, null, "SOLD_OUT", "No seats");
        var (id, intent) = await BookAndStartPayment();
        await SendWebhook("evt_3", "payment_intent.succeeded", intent, 5000m);

        var b = await _db.Bookings.Include(x => x.Payments).AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(BookingStatus.SupplierFailed, b.Status);
        Assert.Equal(PaymentStatus.Refunded, b.Payments.Single().Status);
        Assert.Equal(1, _gateway.Refunds);
    }

    [Fact]
    public async Task Supplier_timeout_marks_booking_for_attention_without_refunding()
    {
        _supplier.OnBook = () => throw new SupplierException("The supplier did not respond in time.", isTimeout: true);
        var (id, intent) = await BookAndStartPayment();
        await SendWebhook("evt_4", "payment_intent.succeeded", intent, 5000m);

        var b = await _db.Bookings.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(BookingStatus.NeedsAttention, b.Status);
        Assert.Equal(0, _gateway.Refunds);

        // An agent retries once the supplier is healthy again.
        _supplier.OnBook = null;
        _db.ChangeTracker.Clear();
        var retried = await _bookings.RetrySupplierAsync(id, "agent:test", default);
        Assert.Equal(BookingStatus.Confirmed, retried.Summary.Status);
    }

    [Fact]
    public async Task Declined_payment_marks_booking_payment_failed()
    {
        var (id, intent) = await BookAndStartPayment();
        await SendWebhook("evt_5", "payment_intent.payment_failed", intent, 5000m);

        var b = await _db.Bookings.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(BookingStatus.PaymentFailed, b.Status);
    }
}
