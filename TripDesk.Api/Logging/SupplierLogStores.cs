using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;

namespace TripDesk.Api.Logging;

public interface ISupplierLogStore
{
    Task WriteAsync(SupplierLog log, CancellationToken ct = default);
    Task<IReadOnlyList<SupplierLog>> GetByCorrelationAsync(string correlationId, CancellationToken ct = default);
}

/// <summary>Stores supplier logs in the relational database, using its own DbContext so log writes never commit other pending changes.</summary>
public class EfSupplierLogStore(IDbContextFactory<AppDbContext> factory, ILogger<EfSupplierLogStore> logger) : ISupplierLogStore
{
    public async Task WriteAsync(SupplierLog log, CancellationToken ct = default)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            db.SupplierLogs.Add(log);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // Logging must never break a booking.
            logger.LogError(ex, "Could not save supplier log for {CorrelationId}", log.CorrelationId);
        }
    }

    public async Task<IReadOnlyList<SupplierLog>> GetByCorrelationAsync(string correlationId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.SupplierLogs.AsNoTracking()
            .Where(l => l.CorrelationId == correlationId)
            .OrderBy(l => l.CreatedAt)
            .ToListAsync(ct);
    }
}

/// <summary>Stores supplier logs as documents in MongoDB (used when Mongo:ConnectionString is set).</summary>
public class MongoSupplierLogStore : ISupplierLogStore
{
    private readonly IMongoCollection<SupplierLog> _collection;
    private readonly ILogger<MongoSupplierLogStore> _logger;

    static MongoSupplierLogStore()
    {
        BsonSerializer.TryRegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));
    }

    public MongoSupplierLogStore(IMongoClient client, IConfiguration config, ILogger<MongoSupplierLogStore> logger)
    {
        _logger = logger;
        var database = client.GetDatabase(config["Mongo:Database"] ?? "tripdesk");
        _collection = database.GetCollection<SupplierLog>("supplier_logs");
        _collection.Indexes.CreateOne(new CreateIndexModel<SupplierLog>(
            Builders<SupplierLog>.IndexKeys.Ascending(l => l.CorrelationId)));
    }

    public async Task WriteAsync(SupplierLog log, CancellationToken ct = default)
    {
        try { await _collection.InsertOneAsync(log, cancellationToken: ct); }
        catch (Exception ex) { _logger.LogError(ex, "Could not save supplier log to MongoDB for {CorrelationId}", log.CorrelationId); }
    }

    public async Task<IReadOnlyList<SupplierLog>> GetByCorrelationAsync(string correlationId, CancellationToken ct = default) =>
        await _collection.Find(l => l.CorrelationId == correlationId).SortBy(l => l.CreatedAt).ToListAsync(ct);
}
