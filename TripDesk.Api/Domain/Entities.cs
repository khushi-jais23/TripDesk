namespace TripDesk.Api.Domain;

public static class Roles
{
    public const string Customer = "Customer";
    public const string Agent = "Agent";
    public const string Admin = "Admin";
    public static readonly string[] All = [Customer, Agent, Admin];
}

public static class Policies
{
    public const string Staff = "Staff";
    public const string AdminOnly = "AdminOnly";
}

public enum BookingStatus
{
    PendingPayment,   // created, waiting for the customer to pay
    PaymentFailed,    // last payment attempt was declined; customer may retry
    NeedsAttention,   // payment captured but supplier confirmation is unknown (e.g. timeout)
    Confirmed,        // paid and ticketed with the supplier (PNR received)
    SupplierFailed,   // supplier rejected the booking; payment refunded automatically
    Cancelled,        // cancelled before any money was taken
    Refunded          // cancelled after confirmation; payment refunded
}

public enum PaymentStatus { Pending, Succeeded, Failed, Refunded }

public class User
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Phone { get; set; }
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = Roles.Customer;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Booking> Bookings { get; set; } = [];
}

public class Booking
{
    public int Id { get; set; }
    public string Reference { get; set; } = "";
    public int UserId { get; set; }
    public User User { get; set; } = null!;

    /// <summary>Client-supplied key that makes "create booking" safe to retry.</summary>
    public string IdempotencyKey { get; set; } = "";

    public string Supplier { get; set; } = "";
    public string OfferId { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Destination { get; set; } = "";
    public DateTime DepartureUtc { get; set; }
    public DateTime ArrivalUtc { get; set; }
    public string Airline { get; set; } = "";
    public string FlightNumber { get; set; } = "";

    public decimal FarePerPassenger { get; set; }
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "INR";

    public BookingStatus Status { get; set; } = BookingStatus.PendingPayment;
    public string? SupplierPnr { get; set; }

    public string ContactEmail { get; set; } = "";
    public string ContactPhone { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Optimistic concurrency token, refreshed on every update.</summary>
    public Guid ConcurrencyStamp { get; set; } = Guid.NewGuid();

    public List<Passenger> Passengers { get; set; } = [];
    public List<Payment> Payments { get; set; } = [];
    public List<BookingNote> Notes { get; set; } = [];
    public List<BookingActivity> Activities { get; set; } = [];

    public void AddActivity(string type, string message, string actor) =>
        Activities.Add(new BookingActivity { Type = type, Message = message, Actor = actor });
}

public class Passenger
{
    public int Id { get; set; }
    public int BookingId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public DateOnly DateOfBirth { get; set; }
}

/// <summary>A payment attempt. Card details are never stored: only the gateway's id and the result.</summary>
public class Payment
{
    public int Id { get; set; }
    public int BookingId { get; set; }
    public Booking Booking { get; set; } = null!;
    public string Provider { get; set; } = "";
    public string ProviderPaymentId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public string? FailureReason { get; set; }
    public string? RefundId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class BookingNote
{
    public int Id { get; set; }
    public int BookingId { get; set; }
    public int AuthorId { get; set; }
    public string AuthorName { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class BookingActivity
{
    public int Id { get; set; }
    public int BookingId { get; set; }
    public string Type { get; set; } = "";
    public string Message { get; set; } = "";
    public string Actor { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Webhook event ids already handled; the primary key blocks double processing.</summary>
public class ProcessedWebhookEvent
{
    public string EventId { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Raw request/response of every supplier call, for investigating live issues.</summary>
public class SupplierLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Supplier { get; set; } = "";
    public string Operation { get; set; } = "";
    public string CorrelationId { get; set; } = "";
    public string Url { get; set; } = "";
    public string? RequestBody { get; set; }
    public string? ResponseBody { get; set; }
    public int? StatusCode { get; set; }
    public long DurationMs { get; set; }
    public bool Success { get; set; }
    public string? Error { get; set; }
    public int Attempt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
