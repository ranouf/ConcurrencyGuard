using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace ConcurrencyGuard.AspNetCore;

internal static class ConcurrencyHttp
{
    public static ConcurrencyPrecondition Start<TContext>(HttpContext http, ConcurrencyRequestState state, Type entityType, string routeKey)
        where TContext : DbContext
    {
        if (!typeof(IConcurrencyEntity).IsAssignableFrom(entityType))
            throw new InvalidOperationException($"{entityType.Name} does not implement IConcurrencyEntity.");
        if (!http.Request.RouteValues.TryGetValue(routeKey, out var value) || value is null)
            throw new InvalidOperationException($"Route parameter '{routeKey}' is required for concurrency protection.");
        var header = http.Request.Headers.IfMatch.ToString();
        ETagSet? tags = null;
        if (!string.IsNullOrWhiteSpace(header))
        {
            try { tags = ETagSet.Parse(header); }
            catch (FormatException) { throw new ConcurrencyPreconditionException(400, "The If-Match header is malformed."); }
        }
        var precondition = new ConcurrencyPrecondition(typeof(TContext), entityType, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!, tags);
        state.Set(precondition);
        return precondition;
    }

    public static ETag ResponseTag<TContext>(TContext db, object value, IETagAssociation associations) where TContext : DbContext
    {
        if (associations.TryGet(value, out var explicitTag)) return explicitTag;
        if (value is not IConcurrencyEntity)
            throw new InvalidOperationException("GenerateETag requires a mapped IConcurrencyEntity result or an explicit token association.");
        var matches = db.ChangeTracker.Entries().Where(entry => ReferenceEquals(entry.Entity, value) && entry.State != EntityState.Detached).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException("The returned entity is not uniquely tracked. A no-tracking, DTO, or detached result needs explicit token association.");
        return ConcurrencyTokenResolver.GetCurrentETag(matches[0]);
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

    public static bool CanEmitTag(HttpContext http) => IsReadMethod(http) || HttpMethods.IsPost(http.Request.Method);

    public static bool NotModified(HttpContext http, ETag current)
    {
        if (!http.Request.Headers.TryGetValue("If-None-Match", out var raw)) return false;
        ETagSet tags;
        try { tags = ETagSet.Parse(raw.ToString()); }
        catch (FormatException) { throw new ConcurrencyPreconditionException(400, "The If-None-Match header is malformed."); }
        return tags.MatchesWeak(current);
    }
}
