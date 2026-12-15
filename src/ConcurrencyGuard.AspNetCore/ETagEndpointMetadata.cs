namespace ConcurrencyGuard.AspNetCore;

/// <summary>Identifies an endpoint with method-dependent conditional request behavior.</summary>
public interface IConcurrencyETagMetadata;

/// <summary>Identifies an endpoint that also permits conditional creation.</summary>
public interface IConcurrencyCreationMetadata
{
    /// <summary>Whether If-None-Match: * is accepted for an insert.</summary>
    bool AllowCreateIfAbsent { get; }
}

internal sealed class ConcurrencyETagEndpointMetadata(bool allowCreateIfAbsent)
    : IConcurrencyETagMetadata, IConcurrencyCreationMetadata
{
    public bool AllowCreateIfAbsent { get; } = allowCreateIfAbsent;
}
