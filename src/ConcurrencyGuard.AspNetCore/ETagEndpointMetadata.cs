namespace ConcurrencyGuard.AspNetCore;

/// <summary>Identifies an endpoint with method-dependent conditional request behavior.</summary>
public interface IConcurrencyETagMetadata;

/// <summary>Identifies the route parameter used for a protected resource.</summary>
public interface IConcurrencyRouteKeyMetadata
{
    /// <summary>The route parameter containing the resource key.</summary>
    string RouteKey { get; }
}

internal sealed class ConcurrencyETagEndpointMetadata(string routeKey)
    : IConcurrencyETagMetadata, IConcurrencyRouteKeyMetadata
{
    public string RouteKey { get; } = routeKey;
}
