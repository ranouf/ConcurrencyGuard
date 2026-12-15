using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Opt-in conditional request filter for Minimal API endpoints.</summary>
public static class ConcurrencyEndpointExtensions
{
    /// <summary>Generates ETags on reads, creates, and successful PUTs; requires If-Match on updates/deletes.</summary>
    public static RouteHandlerBuilder WithConcurrencyETag<TContext, TEntity>(this RouteHandlerBuilder endpoint,
        string routeKey = "id", bool allowCreateIfAbsent = false)
        where TContext : DbContext where TEntity : IConcurrencyEntity
    {
        endpoint.WithMetadata(new ConcurrencyETagEndpointMetadata(allowCreateIfAbsent));
        endpoint.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            var observers = http.RequestServices.GetRequiredService<IConcurrencyGuardInterceptorDispatcher>();
            await ConcurrencyGuardObserverNotifications.RequestAsync(observers, http, typeof(TContext), typeof(TEntity), routeKey);
            if (ConcurrencyHttp.IsMutationMethod(http))
            {
                var state = http.RequestServices.GetRequiredService<ConcurrencyRequestState>();
                ConcurrencyPrecondition precondition;
                try { precondition = ConcurrencyHttp.Start<TContext>(http, state, typeof(TEntity), routeKey, allowCreateIfAbsent); }
                catch (ConcurrencyPreconditionException error) { return Results.Problem(statusCode: error.StatusCode, title: error.Message); }
                object? mutationResult;
                try { mutationResult = await next(invocation); }
                catch (DbUpdateConcurrencyException conflict) when (ConcurrencyHttp.IsTargetConflict(conflict, precondition))
                {
                    await ConcurrencyGuardObserverNotifications.ConflictAsync(observers, http, typeof(TContext), typeof(TEntity),
                        routeKey, ConcurrencyConflictKind.DatabaseConflict);
                    return Results.Problem(statusCode: 412, title: "The resource changed before the update completed.");
                }
                catch (ConcurrencyPreconditionException error)
                {
                    if (error.StatusCode == 412)
                        await ConcurrencyGuardObserverNotifications.ConflictAsync(observers, http, typeof(TContext), typeof(TEntity),
                            routeKey, ConcurrencyConflictKind.PreconditionFailed);
                    return Results.Problem(statusCode: error.StatusCode, title: error.Message);
                }
                if (!precondition.Evaluated && mutationResult is not IStatusCodeHttpResult { StatusCode: 404 })
                {
                    if (precondition.Tags is null && !precondition.CreateIfAbsent)
                        return Results.Problem(statusCode: 428, title: "An If-Match header is required.");
                    if (precondition.CreateIfAbsent && http.RequestServices.GetRequiredService<TContext>().ChangeTracker.Entries()
                            .Any(entry => typeof(TEntity).IsAssignableFrom(entry.Metadata.ClrType) &&
                                          entry.State != EntityState.Detached))
                        return Results.Problem(statusCode: 412, title: "The resource already exists.");
                    if (precondition.PostAuto && precondition.Tags is null)
                        throw new InvalidOperationException("The POST completed without saving a protected resource.");
                    throw new InvalidOperationException("The endpoint completed without evaluating its required If-Match precondition.");
                }
                if (ConcurrencyHttp.CanEmitTag(http) &&
                    mutationResult is not IStatusCodeHttpResult { StatusCode: < 200 or >= 300 })
                {
                    var mutationTag = ConcurrencyHttp.ResourceTag(http.RequestServices.GetRequiredService<TContext>(), http,
                        typeof(TEntity), routeKey);
                    await ConcurrencyGuardObserverNotifications.ResponseAsync(observers, http, typeof(TContext),
                        typeof(TEntity), routeKey,
                        mutationResult is IStatusCodeHttpResult status ? status.StatusCode ?? 200 : 200, mutationTag);
                    http.Response.Headers.ETag = mutationTag.ToString();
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
                var notModified = ConcurrencyHttp.IsReadMethod(http) && ConcurrencyHttp.NotModified(http, tag);
                await ConcurrencyGuardObserverNotifications.ResponseAsync(observers, http, typeof(TContext), typeof(TEntity),
                    routeKey, notModified ? 304 : result is IStatusCodeHttpResult status ? status.StatusCode ?? 200 : 200, tag);
                if (notModified) return Results.StatusCode(304);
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
