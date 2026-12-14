namespace ConcurrencyGuard;

/// <summary>Observes the HTTP and EF Core phases of a guarded resource without changing the concurrency decision.</summary>
public interface IConcurrencyGuardInterceptor
{
    /// <summary>Runs after endpoint selection and before the action or handler.</summary>
    ValueTask OnRequestAsync(ConcurrencyRequestContext context, CancellationToken cancellationToken);

    /// <summary>Runs after validation and before a synchronous database save.</summary>
    void OnSavingChanges(ConcurrencySaveContext context);

    /// <summary>Runs after validation and before an asynchronous database save.</summary>
    ValueTask OnSavingChangesAsync(ConcurrencySaveContext context, CancellationToken cancellationToken);

    /// <summary>Runs after a response ETag is selected and before response headers are written.</summary>
    ValueTask OnResponseAsync(ConcurrencyResponseContext context, CancellationToken cancellationToken);

    /// <summary>Runs when an HTTP precondition or SQL concurrency conflict becomes a 412 response.</summary>
    ValueTask OnConflictAsync(ConcurrencyConflictContext context, CancellationToken cancellationToken);
}

/// <summary>Optional no-op base class so observers implement only the phases they need.</summary>
public abstract class ConcurrencyGuardInterceptor : IConcurrencyGuardInterceptor
{
    /// <inheritdoc />
    public virtual ValueTask OnRequestAsync(ConcurrencyRequestContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public virtual void OnSavingChanges(ConcurrencySaveContext context) { }

    /// <inheritdoc />
    public virtual ValueTask OnSavingChangesAsync(ConcurrencySaveContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public virtual ValueTask OnResponseAsync(ConcurrencyResponseContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public virtual ValueTask OnConflictAsync(ConcurrencyConflictContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}

/// <summary>Read-only data available when a guarded endpoint begins.</summary>
public sealed record ConcurrencyRequestContext(Type DbContextType, Type EntityType, string? ResourceKey, string HttpMethod, string? IfMatch);

/// <summary>Read-only data available before a protected entity is saved.</summary>
public sealed record ConcurrencySaveContext(Type DbContextType, Type EntityType, string? ResourceKey, string Operation, ETag? OriginalETag, bool HasHttpPrecondition);

/// <summary>Read-only data available when a response ETag is selected.</summary>
public sealed record ConcurrencyResponseContext(Type DbContextType, Type EntityType, string? ResourceKey, int StatusCode, ETag ETag);

/// <summary>The reason an HTTP request receives a concurrency response.</summary>
public enum ConcurrencyConflictKind
{
    /// <summary>The client's If-Match value did not match the original token.</summary>
    PreconditionFailed,

    /// <summary>The database rejected an update after the precondition was evaluated.</summary>
    DatabaseConflict
}

/// <summary>Read-only data available when a concurrency conflict becomes HTTP 412.</summary>
public sealed record ConcurrencyConflictContext(Type DbContextType, Type EntityType, string? ResourceKey, ConcurrencyConflictKind Kind);

/// <summary>Internal cross-package observer resolution contract.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public interface IConcurrencyGuardInterceptorDispatcher
{
    /// <summary>Resolves the observers configured for one DbContext in the current DI scope.</summary>
    IReadOnlyList<IConcurrencyGuardInterceptor> ForContext(Type dbContextType);
}
