using Microsoft.AspNetCore.Mvc.Filters;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Generates response ETags on reads, creates, and successful PUTs; requires If-Match on updates/deletes.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConcurrencyETagAttribute(Type entityType) : Attribute, IFilterMetadata, IConcurrencyETagMetadata,
    IConcurrencyPostMutationMetadata, IConcurrencyCreationMetadata
{
    /// <summary>The mapped resource protected by this endpoint.</summary>
    public Type EntityType { get; } = entityType;

    /// <summary>Selects the owning DbContext when more than one is registered.</summary>
    public Type? ContextType { get; set; }

    /// <summary>The route parameter containing the resource's primary key when present.</summary>
    public string RouteKey { get; set; } = "id";

    /// <summary>Allows a PUT to create the resource when the client sends If-None-Match: *.</summary>
    public bool AllowCreateIfAbsent { get; set; }

    /// <summary>Requires If-Match on a POST that modifies an existing resource. Creation POSTs remain unprotected.</summary>
    public bool RequireIfMatchOnPost { get; set; }
}
