using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TripDesk.Api.Common;
using TripDesk.Api.Contracts;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;
using TripDesk.Api.Integrations.Payments;
using TripDesk.Api.Integrations.Supplier;

namespace TripDesk.Api.Services;

public class BookingService(AppDbContext db, ISupplierClient supplier, IPaymentGateway gateway, ILogger<BookingService> logger)
{
    private static readonly TimeSpan MinTimeBeforeDeparture = TimeSpan.FromHours(2);

    public IQueryable<Booking> Full() => db.Bookings
        .Include(b => b.User)
        .Include(b => b.Passengers)
        .Include(b => b.Payments)
        .Include(b => b.Activities)
        .Include(b => b.Notes)
        .AsSplitQuery();

    /// <summary>
    /// Creates a booking after re-checking price and seats with the supplier.
    /// The same Idempotency-Key always returns the same booking, so double clicks and retries never create duplicates.
    /// </summary>
    public async Task<(BookingDetailDto Booking, bool Created)> CreateAsync(
        int userId, CreateBookingRequest req, string? idempotencyKey, string actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            throw AppException.BadRequest("IDEMPOTENCY_KEY_REQUIRED", "Send a unique Idempotency-Key header (max 100 characters) with each new booking.");

        var existing = await Full().FirstOrDefaultAsync(b => b.UserId == userId && b.IdempotencyKey == idempotencyKey, ct);
        if (existing is not null) return (ToDetail(existing, staff: false), false);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (req.Passengers.Any(p => p.DateOfBirth > today))
            throw AppException.BadRequest("INVALID_PASSENGER", "Date of birth cannot be in the future.");

        var reference = NewReference();
        var quote = await supplier.PriceAsync(req.OfferId, reference, ct)
            ?? throw AppException.Conflict("OFFER_NOT_FOUND", "This flight is no longer offered. Please search again.");
        var offer = quote.Offer;

        if (!quote.Available || offer.SeatsLeft < req.Passengers.Count)
            throw AppException.Conflict("OFFER_UNAVAILABLE", "Not enough seats are left on this flight. Please choose another one.");
        if (offer.DepartureUtc - DateTime.UtcNow < MinTimeBeforeDeparture)
            throw AppException.Conflict("TOO_CLOSE_TO_DEPARTURE", "This flight departs too soon to book online.");
        if (offer.Fare != req.ExpectedFarePerPassenger)
            throw AppException.Conflict("PRICE_CHANGED",
                $"The fare changed from {offer.Currency} {req.ExpectedFarePerPassenger:N2} to {offer.Currency} {offer.Fare:N2} per passenger.",
                new Dictionary<string, object?> { ["oldFare"] = req.ExpectedFarePerPassenger, ["newFare"] = offer.Fare, ["currency"] = offer.Currency });

        var booking = new Booking
        {
            Reference = reference,
            UserId = userId,
            IdempotencyKey = idempotencyKey,
            Supplier = supplier.Code,
            OfferId = offer.OfferId,
            Origin = offer.Origin,
            Destination = offer.Destination,
            DepartureUtc = offer.DepartureUtc,
            ArrivalUtc = offer.ArrivalUtc,
            Airline = offer.Airline,
            FlightNumber = offer.FlightNumber,
            FarePerPassenger = offer.Fare,
            TotalAmount = offer.Fare * req.Passengers.Count,
            Currency = offer.Currency,
            ContactEmail = req.ContactEmail.Trim().ToLowerInvariant(),
            ContactPhone = req.ContactPhone.Trim(),
            Passengers = req.Passengers
                .Select(p => new Passenger { FirstName = p.FirstName.Trim(), LastName = p.LastName.Trim(), DateOfBirth = p.DateOfBirth })
                .ToList(),
        };
        booking.AddActivity("Created", $"Booking created for {booking.Passengers.Count} passenger(s), total {booking.Currency} {booking.TotalAmount:N2}.", actor);
        db.Bookings.Add(booking);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two identical requests raced each other: the unique index let only one in. Return that one.
            db.ChangeTracker.Clear();
            var winner = await Full().FirstOrDefaultAsync(b => b.UserId == userId && b.IdempotencyKey == idempotencyKey, ct);
            if (winner is null) throw;
            return (ToDetail(winner, staff: false), false);
        }

        logger.LogInformation("Booking {Reference} created for user {UserId}", booking.Reference, userId);
        var saved = await Full().FirstAsync(b => b.Id == booking.Id, ct);
        return (ToDetail(saved, staff: false), true);
    }

    /// <summary>Called once payment has succeeded: tickets the booking with the supplier.</summary>
    public async Task ConfirmWithSupplierAsync(Booking b, string actor, CancellationToken ct)
    {
        var payment = b.Payments.Where(p => p.Status == PaymentStatus.Succeeded).OrderByDescending(p => p.CreatedAt).FirstOrDefault()
            ?? throw AppException.Conflict("NOT_PAID", "This booking has no successful payment.");

        try
        {
            var result = await supplier.BookAsync(
                new SupplierBookingRequest(b.OfferId, b.Reference, b.Passengers.Select(p => new SupplierPassenger(p.FirstName, p.LastName)).ToList()),
                b.Reference, ct);

            if (result.Success)
            {
                b.SupplierPnr = result.Pnr;
                b.Status = BookingStatus.Confirmed;
                b.AddActivity("Confirmed", $"Supplier confirmed the booking. PNR {result.Pnr}.", actor);
            }
            else
            {
                b.Status = BookingStatus.SupplierFailed;
                b.AddActivity("SupplierRejected", $"Supplier rejected the booking: {result.ErrorCode} {result.ErrorMessage}".Trim(), actor);
                await RefundPaymentAsync(b, payment, "supplier rejected the booking", actor, ct);
            }
        }
        catch (SupplierException ex)
        {
            // We don't know whether the supplier created the ticket, so we must not refund or fail it automatically.
            b.Status = BookingStatus.NeedsAttention;
            b.AddActivity("SupplierUnknown", $"{ex.Message} Payment is captured; an agent should retry the confirmation.", "system");
            logger.LogWarning(ex, "Supplier confirmation unknown for {Reference}", b.Reference);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> RefundPaymentAsync(Booking b, Payment payment, string reason, string actor, CancellationToken ct)
    {
        var refund = await gateway.RefundAsync(payment.ProviderPaymentId, payment.Amount, ct);
        if (refund.Success)
        {
            payment.Status = PaymentStatus.Refunded;
            payment.RefundId = refund.RefundId;
            b.AddActivity("Refunded", $"Refunded {payment.Currency} {payment.Amount:N2} ({reason}). Refund id {refund.RefundId}.", actor);
            return true;
        }

        b.Status = BookingStatus.NeedsAttention;
        b.AddActivity("RefundFailed", $"Refund of {payment.Currency} {payment.Amount:N2} failed: {refund.Error}. Needs manual follow-up.", actor);
        logger.LogError("Refund failed for booking {Reference}: {Error}", b.Reference, refund.Error);
        return false;
    }

    public async Task<BookingDetailDto> CancelAsync(int bookingId, int userId, bool isStaff, string actor, string? reason, CancellationToken ct)
    {
        var b = await Full().FirstOrDefaultAsync(x => x.Id == bookingId, ct);
        if (b is null || (!isStaff && b.UserId != userId)) throw AppException.NotFound("Booking");

        var why = string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason.Trim()}";
        switch (b.Status)
        {
            case BookingStatus.PendingPayment or BookingStatus.PaymentFailed:
                b.Status = BookingStatus.Cancelled;
                b.AddActivity("Cancelled", $"Booking cancelled before payment.{why}", actor);
                break;

            case BookingStatus.Confirmed:
                if (!isStaff && b.DepartureUtc - DateTime.UtcNow < MinTimeBeforeDeparture)
                    throw AppException.Conflict("TOO_LATE_TO_CANCEL", "Bookings can't be cancelled online within 2 hours of departure. Please contact support.");

                await supplier.CancelAsync(b.SupplierPnr!, b.Reference, ct);
                b.AddActivity("SupplierCancelled", $"Supplier cancelled PNR {b.SupplierPnr}.{why}", actor);

                var paid = b.Payments.FirstOrDefault(p => p.Status == PaymentStatus.Succeeded);
                if (paid is null) b.Status = BookingStatus.Cancelled;
                else if (await RefundPaymentAsync(b, paid, "customer cancellation", actor, ct)) b.Status = BookingStatus.Refunded;
                break;

            default:
                throw AppException.Conflict("CANNOT_CANCEL", $"A booking with status {b.Status} cannot be cancelled.");
        }

        await db.SaveChangesAsync(ct);
        return ToDetail(b, isStaff);
    }

    public async Task<BookingDetailDto> RetrySupplierAsync(int bookingId, string actor, CancellationToken ct)
    {
        var b = await Full().FirstOrDefaultAsync(x => x.Id == bookingId, ct) ?? throw AppException.NotFound("Booking");
        if (b.Status != BookingStatus.NeedsAttention || b.SupplierPnr is not null)
            throw AppException.Conflict("NOTHING_TO_RETRY", "Only bookings that need attention and have no PNR can be retried.");

        b.AddActivity("RetryRequested", "Supplier confirmation retried.", actor);
        await ConfirmWithSupplierAsync(b, actor, ct);
        return ToDetail(b, staff: true);
    }

    public async Task<IReadOnlyList<BookingSummaryDto>> ListForUserAsync(int userId, CancellationToken ct) =>
        (await db.Bookings.AsNoTracking().Include(b => b.User).Include(b => b.Passengers)
            .Where(b => b.UserId == userId).OrderByDescending(b => b.CreatedAt).ToListAsync(ct))
        .Select(b => b.ToSummary()).ToList();

    public async Task<BookingDetailDto> GetForUserAsync(int bookingId, int userId, CancellationToken ct)
    {
        var b = await Full().AsNoTracking().FirstOrDefaultAsync(x => x.Id == bookingId && x.UserId == userId, ct)
            ?? throw AppException.NotFound("Booking");
        return ToDetail(b, staff: false);
    }

    public static BookingDetailDto ToDetail(Booking b, bool staff, IReadOnlyList<SupplierLog>? logs = null)
    {
        var canPay = b.Status is BookingStatus.PendingPayment or BookingStatus.PaymentFailed;
        var canCancel = canPay || (b.Status == BookingStatus.Confirmed && b.DepartureUtc - DateTime.UtcNow >= MinTimeBeforeDeparture);

        return new BookingDetailDto(
            b.ToSummary(), b.FarePerPassenger, b.ContactPhone, canPay, canCancel,
            b.Passengers.Select(p => new PassengerDto(p.FirstName, p.LastName, p.DateOfBirth)).ToList(),
            b.Payments.OrderBy(p => p.CreatedAt).Select(p => p.ToDto()).ToList(),
            b.Activities.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => new ActivityDto(a.Type, a.Message, a.Actor, a.CreatedAt)).ToList(),
            staff ? b.Notes.OrderByDescending(n => n.CreatedAt).Select(n => new NoteDto(n.Id, n.AuthorName, n.Text, n.CreatedAt)).ToList() : null,
            staff ? logs?.Select(l => l.ToDto()).ToList() : null);
    }

    private static string NewReference()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return "TD" + new string(Enumerable.Range(0, 8).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }
}
