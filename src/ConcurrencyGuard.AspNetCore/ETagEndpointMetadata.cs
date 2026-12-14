namespace ConcurrencyGuard.AspNetCore;

/// <summary>Identifies an endpoint that generates an ETag.</summary>
public interface IGenerateETagMetadata;

/// <summary>Identifies an endpoint that requires an If-Match precondition.</summary>
public interface IRequireETagMetadata;

internal sealed class GenerateETagEndpointMetadata : IGenerateETagMetadata;

internal sealed class RequireETagEndpointMetadata : IRequireETagMetadata;
