using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using System.Globalization;

namespace ConcurrencyGuard.AspNetCore;

internal static class ConcurrencyHttp
{
    public static ConcurrencyPrecondition Start<TContext>(HttpContext http, ConcurrencyRequestState state, Type entityType, string routeKey, bool allowCreateIfAbsent = false)
        where TContext : DbContext
    {
        if (!typeof(IConcurrencyEntity).IsAssignableFrom(entityType))
            throw new InvalidOperationException($"{entityType.Name} does not implement IConcurrencyEntity.");
        var postAuto = HttpMethods.IsPost(http.Request.Method);
        allowCreateIfAbsent = allowCreateIfAbsent && HttpMethods.IsPut(http.Request.Method);
        var hasRouteKey = http.Request.RouteValues.TryGetValue(routeKey, out var value) && value is not null;
        if (!hasRouteKey && !string.IsNullOrEmpty(routeKey) && !postAuto)
            throw new InvalidOperationException($"Route parameter '{routeKey}' is required for concurrency protection.");
        var header = http.Request.Headers.IfMatch.ToString();
        var noneMatch = http.Request.Headers.IfNoneMatch.ToString();
        if (!string.IsNullOrWhiteSpace(noneMatch) && !allowCreateIfAbsent)
            throw new ConcurrencyPreconditionException(400, "If-None-Match is not supported for this mutation.");
        if (!string.IsNullOrWhiteSpace(header) && !string.IsNullOrWhiteSpace(noneMatch))
            throw new ConcurrencyPreconditionException(400, "Send only one concurrency precondition.");
        var createIfAbsent = false;
        if (!string.IsNullOrWhiteSpace(noneMatch))
        {
            if (noneMatch.Trim() != "*")
                throw new ConcurrencyPreconditionException(400, "Creation requires If-None-Match: *.");
            createIfAbsent = true;
        }
        if (allowCreateIfAbsent && string.IsNullOrWhiteSpace(header) && !createIfAbsent)
            throw new ConcurrencyPreconditionException(428, "If-Match or If-None-Match: * is required.");
        ETagSet? tags = null;
        if (!string.IsNullOrWhiteSpace(header))
        {
            try { tags = ETagSet.Parse(header); }
            catch (FormatException) { throw new ConcurrencyPreconditionException(400, "The If-Match header is malformed."); }
        }
        var precondition = new ConcurrencyPrecondition(typeof(TContext), entityType,
            hasRouteKey ? Convert.ToString(value, CultureInfo.InvariantCulture) : null, tags,
            createIfAbsent, allowCreateIfAbsent, postAuto);
        state.Set(precondition);
        return precondition;
    }

    public static ETag ResourceTag<TContext>(TContext db, HttpContext http, Type entityType, string routeKey) where TContext : DbContext
    {
        if (!typeof(IConcurrencyEntity).IsAssignableFrom(entityType))
            throw new InvalidOperationException($"{entityType.Name} does not implement IConcurrencyEntity.");
        if (db.Model.FindEntityType(entityType) is null)
            throw new InvalidOperationException($"{entityType.Name} is not mapped by {typeof(TContext).Name}.");
        var hasRouteKey = http.Request.RouteValues.TryGetValue(routeKey, out var routeValue) && routeValue is not null;
        if (!hasRouteKey && !string.IsNullOrEmpty(routeKey) && !HttpMethods.IsPost(http.Request.Method))
            throw new InvalidOperationException($"Route parameter '{routeKey}' is required for concurrency protection.");
        var candidates = db.ChangeTracker.Entries()
            .Where(entry => entityType.IsAssignableFrom(entry.Metadata.ClrType) && entry.State != EntityState.Detached &&
                            (!hasRouteKey || ResourceKeyMatches(entry, routeValue!)))
            .ToArray();
        if (candidates.Length != 1)
            throw new InvalidOperationException("ConcurrencyETag requires exactly one tracked resource matching the declared entity type and route key. No database lookup is performed.");
        return ConcurrencyTokenResolver.GetCurrentETag(candidates[0]);
    }

    private static bool ResourceKeyMatches(EntityEntry entry, object routeValue)
    {
        var key = entry.Metadata.FindPrimaryKey();
        if (key?.Properties.Count != 1)
            throw new InvalidOperationException("Automatic response ETags require a single primary-key property.");
        var actual = entry.Property(key.Properties[0].Name).CurrentValue;
        if (actual is Guid guid)
            return Guid.TryParse(Convert.ToString(routeValue, CultureInfo.InvariantCulture), out var parsed) && guid == parsed;
        return string.Equals(Convert.ToString(actual, CultureInfo.InvariantCulture),
            Convert.ToString(routeValue, CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    public static bool IsTargetConflict(DbUpdateConcurrencyException error, ConcurrencyPrecondition? precondition) =>
        precondition is { Evaluated: true, Entity: not null, Tags: not null } && !precondition.Tags.IsWildcard &&
        error.Entries.Any(entry => ReferenceEquals(entry.Entity, precondition.Entity));

    public static ObjectResult Problem(ConcurrencyPreconditionException error) => new(new ProblemDetails
    {
        Status = error.StatusCode,
        Title = error.StatusCode switch
        {
            400 => "Malformed conditional request",
            412 => "Precondition failed",
            428 => "Precondition required",
            _ => "Concurrency error"
        },
        Detail = error.Message
    })
    { StatusCode = error.StatusCode, ContentTypes = { "application/problem+json" } };

    public static bool IsReadMethod(HttpContext http) => HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method);

    public static bool IsMutationMethod(HttpContext http) =>
        HttpMethods.IsPut(http.Request.Method) || HttpMethods.IsPatch(http.Request.Method) ||
        HttpMethods.IsDelete(http.Request.Method) || HttpMethods.IsPost(http.Request.Method);

    public static bool CanEmitTag(HttpContext http) => IsReadMethod(http) ||
        HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsPut(http.Request.Method);

    public static bool NotModified(HttpContext http, ETag current)
    {
        if (!http.Request.Headers.TryGetValue("If-None-Match", out var raw)) return false;
        ETagSet tags;
        try { tags = ETagSet.Parse(raw.ToString()); }
        catch (FormatException) { throw new ConcurrencyPreconditionException(400, "The If-None-Match header is malformed."); }
        return tags.MatchesWeak(current);
    }
}
