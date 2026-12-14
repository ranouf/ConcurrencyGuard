namespace ConcurrencyGuard.Sample;

/// <summary>Shows how one scoped observer can audit every ConcurrencyGuard phase.</summary>
public sealed class LoggingConcurrencyInterceptor(ILogger<LoggingConcurrencyInterceptor> logger) : ConcurrencyGuardInterceptor
{
    /// <inheritdoc />
    public override ValueTask OnRequestAsync(ConcurrencyRequestContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Concurrency request {Method} {Entity} {Key}",
            context.HttpMethod, context.EntityType.Name, context.ResourceKey);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public override void OnSavingChanges(ConcurrencySaveContext context) =>
        logger.LogInformation("Saving {Operation} {Entity} {Key}",
            context.Operation, context.EntityType.Name, context.ResourceKey);

    /// <inheritdoc />
    public override ValueTask OnSavingChangesAsync(ConcurrencySaveContext context, CancellationToken cancellationToken)
    {
        OnSavingChanges(context);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public override ValueTask OnResponseAsync(ConcurrencyResponseContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Concurrency response {StatusCode} {Entity} {Key}",
            context.StatusCode, context.EntityType.Name, context.ResourceKey);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public override ValueTask OnConflictAsync(ConcurrencyConflictContext context, CancellationToken cancellationToken)
    {
        logger.LogWarning("Concurrency conflict {Kind} {Entity} {Key}",
            context.Kind, context.EntityType.Name, context.ResourceKey);
        return ValueTask.CompletedTask;
    }
}
