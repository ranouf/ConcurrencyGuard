using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace ConcurrencyGuard.AspNetCore;

internal static class ConcurrencyGuardObserverNotifications
{
    public static async ValueTask RequestAsync(
        IConcurrencyGuardInterceptorDispatcher dispatcher, HttpContext http, Type dbContextType, Type entityType, string routeKey)
    {
        var interceptors = dispatcher.ForContext(dbContextType);
        if (interceptors.Count == 0) return;
        var context = new ConcurrencyRequestContext(dbContextType, entityType, RouteValue(http, routeKey),
            http.Request.Method, http.Request.Headers.IfMatch.ToString());
        foreach (var interceptor in interceptors)
            await interceptor.OnRequestAsync(context, http.RequestAborted).ConfigureAwait(false);
    }

    public static async ValueTask ResponseAsync(
        IConcurrencyGuardInterceptorDispatcher dispatcher, HttpContext http, Type dbContextType, Type entityType,
        string routeKey, int statusCode, ETag tag)
    {
        var interceptors = dispatcher.ForContext(dbContextType);
        if (interceptors.Count == 0) return;
        var context = new ConcurrencyResponseContext(dbContextType, entityType, RouteValue(http, routeKey), statusCode, tag);
        foreach (var interceptor in interceptors)
            await interceptor.OnResponseAsync(context, http.RequestAborted).ConfigureAwait(false);
    }

    public static async ValueTask ConflictAsync(
        IConcurrencyGuardInterceptorDispatcher dispatcher, HttpContext http, Type dbContextType, Type entityType,
        string routeKey, ConcurrencyConflictKind kind)
    {
        var interceptors = dispatcher.ForContext(dbContextType);
        if (interceptors.Count == 0) return;
        var context = new ConcurrencyConflictContext(dbContextType, entityType, RouteValue(http, routeKey), kind);
        foreach (var interceptor in interceptors)
            await interceptor.OnConflictAsync(context, http.RequestAborted).ConfigureAwait(false);
    }

    private static string? RouteValue(HttpContext http, string routeKey) =>
        http.Request.RouteValues.TryGetValue(routeKey, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;
}
