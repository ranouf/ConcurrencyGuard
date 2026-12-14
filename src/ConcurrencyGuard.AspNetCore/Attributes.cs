using Microsoft.AspNetCore.Mvc.Filters;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Generates an ETag from a tracked EF Core entity returned through a native MVC result.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class GenerateETagAttribute : Attribute, IFilterMetadata, IGenerateETagMetadata
{
    /// <summary>Selects the owning DbContext when more than one is registered.</summary>
    public Type? ContextType { get; set; }
}

/// <summary>Requires a matching If-Match value for a mutation of the identified entity.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireETagAttribute(Type entityType) : Attribute, IFilterMetadata, IRequireETagMetadata
{
    /// <summary>The entity type represented by this endpoint.</summary>
    public Type EntityType { get; } = entityType;

    /// <summary>Selects the owning DbContext when more than one is registered.</summary>
    public Type? ContextType { get; set; }

    /// <summary>The name of the route parameter containing the primary key.</summary>
    public string RouteKey { get; set; } = "id";
}
