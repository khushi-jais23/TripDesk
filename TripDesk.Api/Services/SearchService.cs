using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using TripDesk.Api.Common;
using TripDesk.Api.Contracts;
using TripDesk.Api.Integrations.Supplier;

namespace TripDesk.Api.Services;

/// <summary>Flight search with a short-lived cache (Redis when configured, in-memory otherwise).</summary>
public class SearchService(ISupplierClient supplier, IDistributedCache cache, ILogger<SearchService> logger)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    public async Task<FlightSearchResult> SearchAsync(FlightSearchQuery q, string correlationId, CancellationToken ct)
    {
        var from = q.From.Trim().ToUpperInvariant();
        var to = q.To.Trim().ToUpperInvariant();
        if (from == to) throw AppException.BadRequest("SAME_AIRPORTS", "Origin and destination must be different.");
        if (q.Date < DateOnly.FromDateTime(DateTime.UtcNow)) throw AppException.BadRequest("DATE_IN_PAST", "Choose today or a future date.");

        var key = $"search:v1:{supplier.Code}:{from}:{to}:{q.Date:yyyyMMdd}:{q.Passengers}";
        var offers = await ReadCacheAsync(key, ct);
        var fromCache = offers is not null;

        if (offers is null)
        {
            offers = await supplier.SearchAsync(new FlightSearch(from, to, q.Date, q.Passengers), correlationId, ct);
            await WriteCacheAsync(key, offers, ct);
        }

        var airlines = offers.Select(o => o.Airline).Distinct().Order().ToList();
        IEnumerable<FlightOffer> result = offers;
        if (q.MaxStops is { } maxStops) result = result.Where(o => o.Stops <= maxStops);
        if (q.MaxPrice is { } maxPrice) result = result.Where(o => o.Fare <= maxPrice);
        if (!string.IsNullOrWhiteSpace(q.Airline)) result = result.Where(o => o.Airline.Equals(q.Airline, StringComparison.OrdinalIgnoreCase));

        result = q.Sort?.ToLowerInvariant() switch
        {
            "departure" => result.OrderBy(o => o.DepartureUtc),
            "duration" => result.OrderBy(o => o.DurationMinutes).ThenBy(o => o.Fare),
            _ => result.OrderBy(o => o.Fare).ThenBy(o => o.DepartureUtc),
        };

        return new FlightSearchResult(result.ToList(), airlines, fromCache);
    }

    // A cache outage must slow searches down, not break them.
    private async Task<IReadOnlyList<FlightOffer>?> ReadCacheAsync(string key, CancellationToken ct)
    {
        try
        {
            var json = await cache.GetStringAsync(key, ct);
            return json is null ? null : JsonSerializer.Deserialize<List<FlightOffer>>(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Search cache read failed for {Key}", key);
            return null;
        }
    }

    private async Task WriteCacheAsync(string key, IReadOnlyList<FlightOffer> offers, CancellationToken ct)
    {
        try
        {
            await cache.SetStringAsync(key, JsonSerializer.Serialize(offers),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheFor }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Search cache write failed for {Key}", key);
        }
    }
}
