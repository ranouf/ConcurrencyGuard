using Microsoft.AspNetCore.Mvc.Filters;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Generates response ETags on reads, creates, and successful PUTs; requires If-Match on updates/deletes.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConcurrencyETagAttribute(Type entityType) : Attribute, IFilterMetadata, IConcurrencyETagMetadata,
    IConcurrencyRouteKeyMetadata
{
    /// <summary>The mapped resource protected by this endpoint.</summary>
    public Type EntityType { get; } = entityType;

    /// <summary>Selects the owning DbContext when more than one is registered.</summary>
    public Type? ContextType { get; set; }

    /// <summary>The route parameter containing the resource's primary key; creation POSTs may omit it.</summary>
    public string RouteKey { get; set; } = "id";
}
