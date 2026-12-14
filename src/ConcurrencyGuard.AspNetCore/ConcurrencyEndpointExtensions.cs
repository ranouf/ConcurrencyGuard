using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Opt-in conditional request filter for Minimal API endpoints.</summary>
public static class ConcurrencyEndpointExtensions
{
    /// <summary>Generates ETags on reads/creates and requires If-Match on updates/deletes.</summary>
    public static RouteHandlerBuilder WithConcurrencyETag<TContext, TEntity>(this RouteHandlerBuilder endpoint, string routeKey = "id")
        where TContext : DbContext where TEntity : IConcurrencyEntity
    {
        endpoint.WithMetadata(new ConcurrencyETagEndpointMetadata());
        endpoint.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            if (ConcurrencyHttp.IsMutationMethod(http))
            {
                var state = http.RequestServices.GetRequiredService<ConcurrencyRequestState>();
                ConcurrencyPrecondition precondition;
                try { precondition = ConcurrencyHttp.Start<TContext>(http, state, typeof(TEntity), routeKey); }
                catch (ConcurrencyPreconditionException error) { return Results.Problem(statusCode: error.StatusCode, title: error.Message); }
                object? mutationResult;
                try { mutationResult = await next(invocation); }
                catch (DbUpdateConcurrencyException conflict) when (ConcurrencyHttp.IsTargetConflict(conflict, precondition))
                { return Results.Problem(statusCode: 412, title: "The resource changed before the update completed."); }
                catch (ConcurrencyPreconditionException error)
                { return Results.Problem(statusCode: error.StatusCode, title: error.Message); }
                if (!precondition.Evaluated && mutationResult is not IStatusCodeHttpResult { StatusCode: 404 })
                {
                    if (precondition.Tags is null) return Results.Problem(statusCode: 428, title: "An If-Match header is required.");
                    throw new InvalidOperationException("The endpoint completed without evaluating its required If-Match precondition.");
                }
                return mutationResult;
            }

            var result = await next(invocation);
            if (!ConcurrencyHttp.CanEmitTag(http) || result is IStatusCodeHttpResult { StatusCode: < 200 or >= 300 }) return result;
            var associations = http.RequestServices.GetRequiredService<IETagAssociation>();
            var tag = result is IValueHttpResult { Value: not null } valued && associations.TryGet(valued.Value, out var associated)
                ? associated
                : ConcurrencyHttp.ResourceTag(http.RequestServices.GetRequiredService<TContext>(), http, typeof(TEntity), routeKey);
            try
            {
                if (ConcurrencyHttp.IsReadMethod(http) && ConcurrencyHttp.NotModified(http, tag)) return Results.StatusCode(304);
            }
            catch (ConcurrencyPreconditionException error)
            {
                return Results.Problem(statusCode: error.StatusCode, title: error.Message);
            }
            http.Response.Headers.ETag = tag.ToString();
            return result;
        });
        return endpoint;
    }
}
