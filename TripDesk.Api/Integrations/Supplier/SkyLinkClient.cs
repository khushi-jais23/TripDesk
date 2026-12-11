using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TripDesk.Api.Domain;
using TripDesk.Api.Logging;

namespace TripDesk.Api.Integrations.Supplier;

/// <summary>
/// Client for the "SkyLink" flight supplier, which speaks XML over HTTP.
/// Handles timeouts, retries on transient errors, missing data, and logs every request/response.
/// </summary>
public class SkyLinkClient(HttpClient http, ISupplierLogStore logs, ILogger<SkyLinkClient> logger) : ISupplierClient
{
    private const int MaxLoggedBody = 8000;
    public string Code => "SKYLINK";

    public async Task<IReadOnlyList<FlightOffer>> SearchAsync(FlightSearch q, string correlationId, CancellationToken ct)
    {
        var url = $"availability?from={Uri.EscapeDataString(q.Origin)}&to={Uri.EscapeDataString(q.Destination)}" +
                  $"&date={q.Date:yyyy-MM-dd}&pax={q.Passengers}";
        var (status, body) = await SendAsync("Availability", HttpMethod.Get, url, null, correlationId, maxAttempts: 3, ct);
        if (status != 200) throw new SupplierException($"Supplier availability failed with status {status}.");

        var root = ParseXml(body).Root!;
        var offers = new List<FlightOffer>();
        foreach (var el in root.Elements("Flight"))
        {
            var offer = MapFlight(el);
            if (offer is null) logger.LogWarning("Skipped supplier flight with missing data: {Xml}", el.ToString());
            else if (offer.SeatsLeft >= q.Passengers) offers.Add(offer);
        }
        return offers;
    }

    public async Task<PriceQuote?> PriceAsync(string offerId, string correlationId, CancellationToken ct)
    {
        var (status, body) = await SendAsync("Price", HttpMethod.Get, $"price?offerId={Uri.EscapeDataString(offerId)}", null, correlationId, maxAttempts: 3, ct);
        if (status == 404) return null;
        if (status != 200) throw new SupplierException($"Supplier price check failed with status {status}.");

        var root = ParseXml(body).Root!;
        var offer = MapFlight(root.Element("Flight") ?? throw new SupplierException("Price response has no Flight element."))
                    ?? throw new SupplierException("Price response is missing required flight data.");
        var available = (string?)root.Attribute("available") == "true";
        return new PriceQuote(offer, available);
    }

    public async Task<SupplierBookingResult> BookAsync(SupplierBookingRequest r, string correlationId, CancellationToken ct)
    {
        var xml = new XDocument(new XElement("BookRequest",
            new XAttribute("offerId", r.OfferId),
            new XAttribute("clientRef", r.ClientReference),
            r.Passengers.Select(p => new XElement("Passenger", new XAttribute("first", p.FirstName), new XAttribute("last", p.LastName)))));

        // Retry 5xx errors automatically. A timeout is different: the supplier may have issued the ticket,
        // so it goes to an agent, whose retry is safe because the supplier de-duplicates on clientRef.
        var (status, body) = await SendAsync("Book", HttpMethod.Post, "book", xml.ToString(), correlationId, maxAttempts: 2, ct, retryTimeouts: false);
        var root = ParseXml(body).Root!;

        if (status == 200)
        {
            var pnr = (string?)root.Attribute("pnr");
            return string.IsNullOrWhiteSpace(pnr)
                ? throw new SupplierException("Supplier confirmed the booking but sent no PNR.")
                : new SupplierBookingResult(true, pnr, null, null);
        }
        if (status is >= 400 and < 500 && root.Name == "Error")
            return new SupplierBookingResult(false, null, (string?)root.Attribute("code"), (string?)root.Attribute("message"));

        throw new SupplierException($"Supplier booking failed with status {status}.");
    }

    public async Task CancelAsync(string pnr, string correlationId, CancellationToken ct)
    {
        var xml = new XDocument(new XElement("CancelRequest", new XAttribute("pnr", pnr)));
        var (status, _) = await SendAsync("Cancel", HttpMethod.Post, "cancel", xml.ToString(), correlationId, maxAttempts: 2, ct);
        if (status != 200) throw new SupplierException($"Supplier cancellation failed with status {status}.");
    }

    private static FlightOffer? MapFlight(XElement el)
    {
        string? A(string name) => (string?)el.Attribute(name);
        var id = A("id"); var airline = A("airline"); var number = A("number");
        var from = A("from"); var to = A("to");
        if (new[] { id, airline, number, from, to }.Any(string.IsNullOrWhiteSpace)) return null;

        if (!DateTimeOffset.TryParse(A("depart"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dep) ||
            !DateTimeOffset.TryParse(A("arrive"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var arr) ||
            !decimal.TryParse(A("fare"), NumberStyles.Number, CultureInfo.InvariantCulture, out var fare) || fare <= 0)
            return null;

        int.TryParse(A("stops"), out var stops);
        if (!int.TryParse(A("seats"), out var seats)) seats = 9;

        return new FlightOffer(id!, "SKYLINK", airline!, number!, from!, to!, dep.UtcDateTime, arr.UtcDateTime,
            (int)(arr - dep).TotalMinutes, stops, fare, A("currency") ?? "INR", seats);
    }

    private static XDocument ParseXml(string body)
    {
        try { return XDocument.Parse(body); }
        catch (XmlException ex) { throw new SupplierException("Supplier returned invalid XML.", inner: ex); }
    }

    private async Task<(int Status, string Body)> SendAsync(
        string operation, HttpMethod method, string url, string? requestBody, string correlationId, int maxAttempts, CancellationToken ct,
        bool retryTimeouts = true)
    {
        for (var attempt = 1; ; attempt++)
        {
            var sw = Stopwatch.StartNew();
            var log = new SupplierLog
            {
                Supplier = Code, Operation = operation, CorrelationId = correlationId,
                Url = new Uri(http.BaseAddress!, url).ToString(), RequestBody = Truncate(requestBody), Attempt = attempt,
            };
            try
            {
                using var req = new HttpRequestMessage(method, url);
                req.Headers.Add("X-Correlation-Id", correlationId);
                if (requestBody is not null) req.Content = new StringContent(requestBody, Encoding.UTF8, "application/xml");

                using var res = await http.SendAsync(req, ct);
                var body = await res.Content.ReadAsStringAsync(ct);

                log.StatusCode = (int)res.StatusCode;
                log.ResponseBody = Truncate(body);
                log.Success = res.IsSuccessStatusCode;
                log.DurationMs = sw.ElapsedMilliseconds;
                await logs.WriteAsync(log, CancellationToken.None);

                if ((int)res.StatusCode >= 500 && attempt < maxAttempts)
                {
                    logger.LogWarning("Supplier {Operation} returned {Status}, retrying (attempt {Attempt})", operation, (int)res.StatusCode, attempt);
                    await Task.Delay(300 * attempt, ct);
                    continue;
                }
                return ((int)res.StatusCode, body);
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                var timedOut = ex is TaskCanceledException;
                log.Error = timedOut ? $"Timed out after {http.Timeout.TotalSeconds:0}s" : ex.Message;
                log.DurationMs = sw.ElapsedMilliseconds;
                await logs.WriteAsync(log, CancellationToken.None);

                if (attempt < maxAttempts && (retryTimeouts || !timedOut))
                {
                    logger.LogWarning("Supplier {Operation} failed ({Error}), retrying (attempt {Attempt})", operation, log.Error, attempt);
                    await Task.Delay(300 * attempt, ct);
                    continue;
                }
                throw new SupplierException(timedOut ? "The supplier did not respond in time." : "The supplier could not be reached.", timedOut, ex);
            }
        }
    }

    private static string? Truncate(string? s) => s is null || s.Length <= MaxLoggedBody ? s : s[..MaxLoggedBody] + "…[truncated]";
}
