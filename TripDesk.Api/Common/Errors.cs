using System.Net;
using Microsoft.EntityFrameworkCore;
using TripDesk.Api.Integrations.Supplier;

namespace TripDesk.Api.Common;

/// <summary>An expected business error that maps to a specific HTTP status and error code.</summary>
public class AppException(int statusCode, string code, string message, IDictionary<string, object?>? extensions = null)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public IDictionary<string, object?> Extensions { get; } = extensions ?? new Dictionary<string, object?>();

    public static AppException NotFound(string what) => new(404, "NOT_FOUND", $"{what} was not found.");
    public static AppException Conflict(string code, string message, IDictionary<string, object?>? ext = null) => new(409, code, message, ext);
    public static AppException BadRequest(string code, string message) => new(400, code, message);
    public static AppException Forbidden() => new(403, "FORBIDDEN", "You do not have access to this resource.");
}

/// <summary>Turns every exception into an RFC 7807 problem response and logs unexpected ones.</summary>
public class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await next(ctx);
        }
        catch (Exception ex) when (!ctx.Response.HasStarted)
        {
            var (status, code, message, ext) = ex switch
            {
                AppException a => (a.StatusCode, a.Code, a.Message, a.Extensions),
                SupplierException s => ((int)HttpStatusCode.BadGateway, "SUPPLIER_ERROR", s.Message, null),
                DbUpdateConcurrencyException => (409, "CONCURRENCY_CONFLICT", "This record was changed by someone else. Reload and try again.", null),
                OperationCanceledException when ctx.RequestAborted.IsCancellationRequested => (499, "CLIENT_CLOSED", "Request cancelled.", null),
                _ => (500, "SERVER_ERROR", "Something went wrong. Quote the trace id when reporting this.", (IDictionary<string, object?>?)null)
            };

            if (status >= 500) logger.LogError(ex, "Unhandled error {Code} on {Method} {Path}", code, ctx.Request.Method, ctx.Request.Path);
            else logger.LogWarning("Request failed {Status} {Code}: {Message}", status, code, message);

            var problem = new Dictionary<string, object?>
            {
                ["type"] = $"https://tripdesk.local/errors/{code.ToLowerInvariant()}",
                ["title"] = code,
                ["status"] = status,
                ["detail"] = message,
                ["code"] = code,
                ["traceId"] = ctx.TraceIdentifier,
            };
            if (ext is not null) foreach (var kv in ext) problem[kv.Key] = kv.Value;

            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/problem+json";
            await ctx.Response.WriteAsJsonAsync(problem);
        }
    }
}

/// <summary>Reads or creates X-Correlation-Id so one request can be traced across logs and supplier calls.</summary>
public class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string Header = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext ctx)
    {
        var id = ctx.Request.Headers[Header].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) id = Guid.NewGuid().ToString("N");
        ctx.TraceIdentifier = id;
        ctx.Response.Headers[Header] = id;
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
            await next(ctx);
    }
}
