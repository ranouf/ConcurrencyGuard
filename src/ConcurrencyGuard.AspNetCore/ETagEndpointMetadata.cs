namespace ConcurrencyGuard.AspNetCore;

/// <summary>Identifies an endpoint with method-dependent conditional request behavior.</summary>
public interface IConcurrencyETagMetadata;

internal sealed class ConcurrencyETagEndpointMetadata : IConcurrencyETagMetadata;
