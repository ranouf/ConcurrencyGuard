namespace ConcurrencyGuard;

/// <summary>Request-scoped access to an HTTP concurrency precondition.</summary>
public interface IConcurrencyPreconditionAccessor
{
    /// <summary>The precondition for the current operation, if any.</summary>
    ConcurrencyPrecondition? Current { get; }
}

/// <summary>Identifies the intended resource independently of its token.</summary>
public sealed class ConcurrencyPrecondition
{
    /// <summary>Creates a precondition tied to an entity type and primary key.</summary>
    public ConcurrencyPrecondition(Type contextType, Type entityType, string? key, ETagSet? tags,
        bool createIfAbsent = false, bool allowCreateIfAbsent = false, bool postAuto = false)
    {
        ContextType = contextType;
        EntityType = entityType;
        Key = key;
        Tags = tags;
        CreateIfAbsent = createIfAbsent;
        AllowCreateIfAbsent = allowCreateIfAbsent;
        PostAuto = postAuto;
    }

    /// <summary>The context that owns the resource.</summary>
    public Type ContextType { get; }
    /// <summary>The mapped entity type.</summary>
    public Type EntityType { get; }
    /// <summary>The route primary key, or null when the endpoint selects one tracked resource.</summary>
    public string? Key { get; }
    /// <summary>Client-supplied tags.</summary>
    public ETagSet? Tags { get; }
    /// <summary>Whether the client requires the resource to be absent before insertion.</summary>
    public bool CreateIfAbsent { get; }
    /// <summary>Whether an insert is a supported outcome for this endpoint.</summary>
    public bool AllowCreateIfAbsent { get; }
    /// <summary>Whether a POST derives creation or mutation behavior from EF Core entity state.</summary>
    public bool PostAuto { get; }
    /// <summary>Whether SaveChanges evaluated this precondition.</summary>
    public bool Evaluated { get; private set; }
    /// <summary>Whether a protected SaveChanges completed.</summary>
    public bool Saved { get; private set; }
    /// <summary>The protected tracked entity.</summary>
    public object? Entity { get; private set; }

    /// <summary>Records the tracked resource selected by the interceptor.</summary>
    public void MarkEvaluated(object entity)
    {
        Entity = entity;
        Evaluated = true;
    }

    /// <summary>Records successful completion of the protected save.</summary>
    public void MarkSaved() => Saved = true;
}

/// <summary>A safe, status-coded precondition failure.</summary>
public sealed class ConcurrencyPreconditionException(int statusCode, string message) : Exception(message)
{
    /// <summary>The HTTP status to return.</summary>
    public int StatusCode { get; } = statusCode;
}
