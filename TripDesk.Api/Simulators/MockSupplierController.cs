using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc;

namespace TripDesk.Api.Simulators;

/// <summary>
/// Stands in for an external flight supplier ("SkyLink") that speaks XML.
/// In production this would be a third-party system (Amadeus, Sabre, an airline NDC API, ...).
///
/// Test hooks:
///  - passenger last name "FAIL"  -> supplier rejects the booking (SOLD_OUT)
///  - passenger last name "SLOW"  -> supplier responds after 8s (our client times out at 5s)
///  - about 1 in 5 offers re-prices ~6% higher at booking time (tests the price-change flow)
/// </summary>
[ApiController]
[Route("mock-supplier")]
[ApiExplorerSettings(GroupName = "simulators")]
public class MockSupplierController(ILogger<MockSupplierController> logger) : ControllerBase
{
    private static readonly ConcurrentDictionary<string, string> PnrByClientRef = new();
    private static readonly ConcurrentDictionary<string, bool> CancelledPnrs = new();

    [HttpGet("availability")]
    public IActionResult Availability(string from, string to, DateOnly date, int pax = 1)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || from.Equals(to, StringComparison.OrdinalIgnoreCase))
            return Xml(400, Error("INVALID_ROUTE", "Origin and destination must differ."));

        var flights = FlightGenerator.Generate(from.ToUpperInvariant(), to.ToUpperInvariant(), date);
        var doc = new XElement("AvailabilityResponse",
            new XAttribute("supplier", "SKYLINK"),
            new XAttribute("generatedAt", DateTimeOffset.UtcNow.ToString("o")),
            flights.Select(f => FlightXml(f, f.BaseFare)));
        return Xml(200, doc);
    }

    [HttpGet("price")]
    public IActionResult Price(string offerId)
    {
        var f = FlightGenerator.Find(offerId);
        if (f is null) return Xml(404, Error("OFFER_NOT_FOUND", "Unknown or expired offer."));
        return Xml(200, new XElement("PriceResponse",
            new XAttribute("available", f.Seats > 0 ? "true" : "false"),
            FlightXml(f, FlightGenerator.CurrentFare(f))));
    }

    [HttpPost("book")]
    public async Task<IActionResult> Book(CancellationToken ct)
    {
        var req = await ReadXmlAsync(ct);
        if (req is null) return Xml(400, Error("BAD_XML", "Request is not valid XML."));

        var offerId = (string?)req.Attribute("offerId");
        var clientRef = (string?)req.Attribute("clientRef");
        var lastNames = req.Elements("Passenger").Select(p => ((string?)p.Attribute("last") ?? "").ToUpperInvariant()).ToList();
        if (string.IsNullOrWhiteSpace(offerId) || string.IsNullOrWhiteSpace(clientRef) || lastNames.Count == 0)
            return Xml(400, Error("MISSING_DATA", "offerId, clientRef and at least one Passenger are required."));
        if (FlightGenerator.Find(offerId) is null) return Xml(404, Error("OFFER_NOT_FOUND", "Unknown or expired offer."));

        if (lastNames.Contains("FAIL")) return Xml(422, Error("SOLD_OUT", "No seats left in the requested fare class."));

        // Idempotent on clientRef: a retried request gets the same PNR instead of a second ticket.
        var isRetry = PnrByClientRef.ContainsKey(clientRef);
        var pnr = PnrByClientRef.GetOrAdd(clientRef, _ => NewPnr());

        // "SLOW" issues the ticket but answers too late the first time, like a real supplier under load.
        if (lastNames.Contains("SLOW") && !isRetry) await Task.Delay(TimeSpan.FromSeconds(8), CancellationToken.None);
        logger.LogInformation("Mock supplier booked {ClientRef} as PNR {Pnr}", clientRef, pnr);
        return Xml(200, new XElement("BookResponse", new XAttribute("status", "CONFIRMED"), new XAttribute("pnr", pnr), new XAttribute("clientRef", clientRef)));
    }

    [HttpPost("cancel")]
    public async Task<IActionResult> Cancel(CancellationToken ct)
    {
        var req = await ReadXmlAsync(ct);
        var pnr = (string?)req?.Attribute("pnr");
        if (string.IsNullOrWhiteSpace(pnr) || !PnrByClientRef.Values.Contains(pnr))
            return Xml(404, Error("PNR_NOT_FOUND", "Unknown PNR."));
        CancelledPnrs[pnr] = true;
        return Xml(200, new XElement("CancelResponse", new XAttribute("pnr", pnr), new XAttribute("status", "CANCELLED")));
    }

    private static XElement FlightXml(GeneratedFlight f, decimal fare) => new("Flight",
        new XAttribute("id", f.Id),
        new XAttribute("airline", f.Airline),
        new XAttribute("number", f.Number),
        new XAttribute("from", f.From),
        new XAttribute("to", f.To),
        new XAttribute("depart", f.Depart.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)),
        new XAttribute("arrive", f.Arrive.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)),
        new XAttribute("stops", f.Stops),
        new XAttribute("fare", fare.ToString("0.00", CultureInfo.InvariantCulture)),
        new XAttribute("currency", "INR"),
        new XAttribute("seats", f.Seats));

    private static XElement Error(string code, string message) =>
        new("Error", new XAttribute("code", code), new XAttribute("message", message));

    private static ContentResult Xml(int status, XElement root) =>
        new() { StatusCode = status, ContentType = "application/xml", Content = new XDocument(root).ToString() };

    private async Task<XElement?> ReadXmlAsync(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var body = await reader.ReadToEndAsync(ct);
        try { return XDocument.Parse(body).Root; }
        catch (XmlException) { return null; }
    }

    private static string NewPnr()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        return new string(Enumerable.Range(0, 6).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }
}

public record GeneratedFlight(string Id, string Airline, string Number, string From, string To,
    DateTimeOffset Depart, DateTimeOffset Arrive, int Stops, decimal BaseFare, int Seats);

/// <summary>Generates the same flights for the same route and date every time, so offers can be re-priced later.</summary>
public static class FlightGenerator
{
    private static readonly (string Code, string Name)[] Airlines =
        [("6E", "IndiGo"), ("AI", "Air India"), ("UK", "Vistara"), ("SG", "SpiceJet"), ("QP", "Akasa Air")];
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    public static List<GeneratedFlight> Generate(string from, string to, DateOnly date)
    {
        var rng = new Random(StableHash($"{from}|{to}|{date:yyyyMMdd}"));
        var count = 6 + rng.Next(4);
        var list = new List<GeneratedFlight>();
        for (var i = 0; i < count; i++)
        {
            var (code, name) = Airlines[rng.Next(Airlines.Length)];
            var depart = new DateTimeOffset(date.Year, date.Month, date.Day, 5 + rng.Next(17), rng.Next(4) * 15, 0, Ist);
            var minutes = 75 + rng.Next(0, 240);
            var stops = minutes > 220 ? 1 : 0;
            var fare = Math.Round(2800m + rng.Next(0, 9200) + stops * -400m, 0);
            list.Add(new GeneratedFlight(
                $"SL-{from}-{to}-{date:yyyyMMdd}-{i}", name, $"{code} {100 + rng.Next(900)}", from, to,
                depart, depart.AddMinutes(minutes), stops, fare, 1 + rng.Next(9)));
        }
        return list;
    }

    public static GeneratedFlight? Find(string offerId)
    {
        var p = offerId.Split('-');
        if (p.Length != 5 || p[0] != "SL" ||
            !DateOnly.TryParseExact(p[3], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            !int.TryParse(p[4], out var index)) return null;
        var flights = Generate(p[1], p[2], date);
        return index >= 0 && index < flights.Count ? flights[index] : null;
    }

    /// <summary>About one offer in five costs ~6% more when re-checked, like a real fare changing between search and booking.</summary>
    public static decimal CurrentFare(GeneratedFlight f) =>
        StableHash(f.Id) % 5 == 0 ? Math.Round(f.BaseFare * 1.06m, 0) : f.BaseFare;

    // string.GetHashCode() changes on every run; FNV-1a doesn't.
    private static int StableHash(string s)
    {
        unchecked
        {
            var hash = (int)2166136261;
            foreach (var c in s) hash = (hash ^ c) * 16777619;
            return hash & 0x7fffffff;
        }
    }
}
