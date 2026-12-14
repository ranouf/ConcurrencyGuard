using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Opt-in conditional request filters for Minimal API endpoints.</summary>
public static class ConcurrencyEndpointExtensions
{
    /// <summary>Generates an ETag for a tracked entity returned by a native Minimal API result.</summary>
    public static RouteHandlerBuilder WithETag<TContext>(this RouteHandlerBuilder endpoint) where TContext : DbContext
    {
        endpoint.WithMetadata(new GenerateETagEndpointMetadata());
        endpoint.AddEndpointFilter(async (invocation, next) =>
        {
            var result = await next(invocation);
            if (!ConcurrencyHttp.CanEmitTag(invocation.HttpContext) || result is not IValueHttpResult { Value: not null } valued ||
                result is IStatusCodeHttpResult { StatusCode: < 200 or >= 300 }) return result;
            var db = invocation.HttpContext.RequestServices.GetRequiredService<TContext>();
            var tag = ConcurrencyHttp.ResponseTag(db, valued.Value,
                invocation.HttpContext.RequestServices.GetRequiredService<IETagAssociation>());
            try
            {
                if (ConcurrencyHttp.IsReadMethod(invocation.HttpContext) && ConcurrencyHttp.NotModified(invocation.HttpContext, tag)) return Results.StatusCode(304);
            }
            catch (ConcurrencyPreconditionException error)
            {
                return Results.Problem(statusCode: error.StatusCode, title: error.Message);
            }
            invocation.HttpContext.Response.Headers.ETag = tag.ToString();
            return result;
        });
        return endpoint;
    }

    /// <summary>Requires an If-Match precondition for a mutation of a route-identified entity.</summary>
    public static RouteHandlerBuilder RequireETag<TContext, TEntity>(this RouteHandlerBuilder endpoint, string routeKey = "id")
        where TContext : DbContext where TEntity : IConcurrencyEntity
    {
        endpoint.WithMetadata(new RequireETagEndpointMetadata());
        endpoint.AddEndpointFilter(async (invocation, next) =>
        {
            var state = invocation.HttpContext.RequestServices.GetRequiredService<ConcurrencyRequestState>();
            ConcurrencyPrecondition precondition;
            try { precondition = ConcurrencyHttp.Start<TContext>(invocation.HttpContext, state, typeof(TEntity), routeKey); }
            catch (ConcurrencyPreconditionException error) { return Results.Problem(statusCode: error.StatusCode, title: error.Message); }
            object? result;
            try { result = await next(invocation); }
            catch (DbUpdateConcurrencyException conflict) when (ConcurrencyHttp.IsTargetConflict(conflict, precondition))
            { return Results.Problem(statusCode: 412, title: "The resource changed before the update completed."); }
            catch (ConcurrencyPreconditionException error)
            { return Results.Problem(statusCode: error.StatusCode, title: error.Message); }
            if (!precondition.Evaluated && result is not IStatusCodeHttpResult { StatusCode: 404 })
            {
                if (precondition.Tags is null) return Results.Problem(statusCode: 428, title: "An If-Match header is required.");
                throw new InvalidOperationException("The endpoint completed without evaluating its required If-Match precondition.");
            }
            return result;
        });
        return endpoint;
    }
}
