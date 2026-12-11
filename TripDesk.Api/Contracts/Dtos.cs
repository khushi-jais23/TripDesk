using System.ComponentModel.DataAnnotations;
using TripDesk.Api.Domain;
using TripDesk.Api.Integrations.Supplier;

namespace TripDesk.Api.Contracts;

// ---------- Auth ----------
public record RegisterRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MinLength(8), MaxLength(100)] string Password,
    [Required, MaxLength(120)] string FullName,
    [MaxLength(30)] string? Phone);

public record LoginRequest([Required, EmailAddress] string Email, [Required] string Password);
public record UserDto(int Id, string Email, string FullName, string? Phone, string Role);
public record AuthResponse(string Token, DateTime ExpiresAt, UserDto User);

// ---------- Search ----------
public record FlightSearchQuery(
    [Required, StringLength(3, MinimumLength = 3)] string From,
    [Required, StringLength(3, MinimumLength = 3)] string To,
    [Required] DateOnly Date,
    [Range(1, 9)] int Passengers = 1,
    string? Sort = "price",
    int? MaxStops = null,
    decimal? MaxPrice = null,
    string? Airline = null);

public record FlightSearchResult(IReadOnlyList<FlightOffer> Offers, IReadOnlyList<string> Airlines, bool FromCache);

// ---------- Bookings ----------
public record PassengerInput(
    [Required, MaxLength(60)] string FirstName,
    [Required, MaxLength(60)] string LastName,
    [Required] DateOnly DateOfBirth);

public record CreateBookingRequest(
    [Required, MaxLength(80)] string OfferId,
    [Range(0.01, 10_000_000)] decimal ExpectedFarePerPassenger,
    [Required, EmailAddress, MaxLength(256)] string ContactEmail,
    [Required, MaxLength(30)] string ContactPhone,
    [Required, MinLength(1), MaxLength(9)] List<PassengerInput> Passengers);

public record CancelRequest([MaxLength(500)] string? Reason);

public record BookingSummaryDto(
    int Id, string Reference, BookingStatus Status, string Origin, string Destination,
    DateTime DepartureUtc, DateTime ArrivalUtc, string Airline, string FlightNumber,
    int PassengerCount, decimal TotalAmount, string Currency, string? Pnr,
    string CustomerName, string ContactEmail, DateTime CreatedAt);

public record PassengerDto(string FirstName, string LastName, DateOnly DateOfBirth);
public record PaymentDto(int Id, string Provider, string ProviderPaymentId, decimal Amount, string Currency, PaymentStatus Status, string? FailureReason, string? RefundId, DateTime CreatedAt, DateTime UpdatedAt);
public record NoteDto(int Id, string AuthorName, string Text, DateTime CreatedAt);
public record ActivityDto(string Type, string Message, string Actor, DateTime CreatedAt);
public record SupplierLogDto(string Operation, string Url, int? StatusCode, bool Success, string? Error, long DurationMs, int Attempt, string? RequestBody, string? ResponseBody, DateTime CreatedAt);

public record BookingDetailDto(
    BookingSummaryDto Summary,
    decimal FarePerPassenger,
    string ContactPhone,
    bool CanPay,
    bool CanCancel,
    IReadOnlyList<PassengerDto> Passengers,
    IReadOnlyList<PaymentDto> Payments,
    IReadOnlyList<ActivityDto> Activity,
    IReadOnlyList<NoteDto>? Notes = null,
    IReadOnlyList<SupplierLogDto>? SupplierLogs = null);

// ---------- Payments ----------
public record StartPaymentResponse(int PaymentId, string ClientSecret, decimal Amount, string Currency, string ChargeUrl);

// ---------- CRM ----------
public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);
public record AddNoteRequest([Required, MaxLength(2000)] string Text);
public record CustomerDto(int Id, string FullName, string Email, string? Phone, int Bookings, decimal TotalPaid, DateTime CreatedAt);
public record DashboardDto(int TotalBookings, Dictionary<string, int> ByStatus, decimal Revenue, int NeedsAttention, IReadOnlyList<BookingSummaryDto> Recent);
public record ChangeRoleRequest([Required] string Role);

public static class Mapping
{
    public static UserDto ToDto(this User u) => new(u.Id, u.Email, u.FullName, u.Phone, u.Role);

    /// <summary>Requires User and Passengers to be loaded.</summary>
    public static BookingSummaryDto ToSummary(this Booking b) => new(
        b.Id, b.Reference, b.Status, b.Origin, b.Destination, b.DepartureUtc, b.ArrivalUtc,
        b.Airline, b.FlightNumber, b.Passengers.Count, b.TotalAmount, b.Currency, b.SupplierPnr,
        b.User?.FullName ?? "", b.ContactEmail, b.CreatedAt);

    public static PaymentDto ToDto(this Payment p) => new(
        p.Id, p.Provider, p.ProviderPaymentId, p.Amount, p.Currency, p.Status, p.FailureReason, p.RefundId, p.CreatedAt, p.UpdatedAt);

    public static SupplierLogDto ToDto(this SupplierLog l) => new(
        l.Operation, l.Url, l.StatusCode, l.Success, l.Error, l.DurationMs, l.Attempt, l.RequestBody, l.ResponseBody, l.CreatedAt);
}
