namespace ConcurrencyGuard.AspNetCore;

/// <summary>Identifies an endpoint with method-dependent conditional request behavior.</summary>
public interface IConcurrencyETagMetadata;

/// <summary>Identifies a POST that changes an existing resource and requires If-Match.</summary>
public interface IConcurrencyPostMutationMetadata
{
    /// <summary>Whether the POST requires an existing resource ETag.</summary>
    bool RequireIfMatchOnPost { get; }
}

/// <summary>Identifies an endpoint that also permits conditional creation.</summary>
public interface IConcurrencyCreationMetadata
{
    /// <summary>Whether If-None-Match: * is accepted for an insert.</summary>
    bool AllowCreateIfAbsent { get; }
}

internal sealed class ConcurrencyETagEndpointMetadata(bool requireIfMatchOnPost, bool allowCreateIfAbsent)
    : IConcurrencyETagMetadata, IConcurrencyPostMutationMetadata, IConcurrencyCreationMetadata
{
    public bool RequireIfMatchOnPost { get; } = requireIfMatchOnPost;
    public bool AllowCreateIfAbsent { get; } = allowCreateIfAbsent;
}
