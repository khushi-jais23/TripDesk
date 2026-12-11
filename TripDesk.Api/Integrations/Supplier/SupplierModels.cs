namespace TripDesk.Api.Integrations.Supplier;

/// <summary>Normalized flight offer: the same shape whatever supplier it came from.</summary>
public record FlightOffer(
    string OfferId, string Supplier, string Airline, string FlightNumber,
    string Origin, string Destination, DateTime DepartureUtc, DateTime ArrivalUtc,
    int DurationMinutes, int Stops, decimal Fare, string Currency, int SeatsLeft);

public record FlightSearch(string Origin, string Destination, DateOnly Date, int Passengers);
public record PriceQuote(FlightOffer Offer, bool Available);
public record SupplierPassenger(string FirstName, string LastName);
public record SupplierBookingRequest(string OfferId, string ClientReference, IReadOnlyList<SupplierPassenger> Passengers);
public record SupplierBookingResult(bool Success, string? Pnr, string? ErrorCode, string? ErrorMessage);

/// <summary>The supplier could not be reached, timed out, or returned something unusable.</summary>
public class SupplierException(string message, bool isTimeout = false, Exception? inner = null) : Exception(message, inner)
{
    public bool IsTimeout { get; } = isTimeout;
}

public interface ISupplierClient
{
    string Code { get; }
    Task<IReadOnlyList<FlightOffer>> SearchAsync(FlightSearch query, string correlationId, CancellationToken ct);
    Task<PriceQuote?> PriceAsync(string offerId, string correlationId, CancellationToken ct);
    Task<SupplierBookingResult> BookAsync(SupplierBookingRequest request, string correlationId, CancellationToken ct);
    Task CancelAsync(string pnr, string correlationId, CancellationToken ct);
}
