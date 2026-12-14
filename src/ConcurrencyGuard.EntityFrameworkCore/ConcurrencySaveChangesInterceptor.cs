using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ConcurrencyGuard.EntityFrameworkCore;

/// <summary>Checks an HTTP precondition against EF Core's original concurrency token before writing.</summary>
public sealed class ConcurrencySaveChangesInterceptor(IConcurrencyPreconditionAccessor accessor) : SaveChangesInterceptor
{
    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Validate(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Validate(eventData.Context);
        return ValueTask.FromResult(result);
    }

    /// <inheritdoc />
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        MarkSaved(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        MarkSaved(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Validate(DbContext? db)
    {
        var precondition = accessor.Current;
        if (db is null || precondition is null) return;
        db.ChangeTracker.DetectChanges();
        var candidates = db.ChangeTracker.Entries()
            .Where(entry => entry.Entity is IConcurrencyEntity && entry.State is EntityState.Modified or EntityState.Deleted)
            .ToArray();
        if (precondition.ContextType != db.GetType())
        {
            if (candidates.Length > 0)
                throw new InvalidOperationException("The request modifies a protected entity in a different DbContext; explicit resource coordination is required.");
            return;
        }
        if (precondition.Saved) throw new InvalidOperationException("A second protected SaveChanges in one request is not supported.");
        if (candidates.Length == 0) return;
        if (candidates.Length != 1)
            throw new InvalidOperationException("The request modifies multiple protected entities; explicitly identify the resource before saving.");
        var target = candidates[0];
        if (target.Metadata.ClrType != precondition.EntityType || !KeyMatches(target, precondition.Key))
            throw new InvalidOperationException("The modified entity does not match the resource identified by the HTTP route.");

        if (precondition.Tags is null)
            throw new ConcurrencyPreconditionException(428, "An If-Match header is required.");
        var current = ConcurrencyTokenResolver.GetOriginalETag(target);
        precondition.MarkEvaluated(target.Entity);
        if (!precondition.Tags.MatchesStrong(current))
            throw new ConcurrencyPreconditionException(412, "The If-Match precondition failed.");
    }

    private void MarkSaved(DbContext? db)
    {
        var precondition = accessor.Current;
        if (db is not null && precondition?.ContextType == db.GetType() && precondition.Evaluated)
            precondition.MarkSaved();
    }

    private static bool KeyMatches(EntityEntry entry, string routeKey)
    {
        var key = entry.Metadata.FindPrimaryKey();
        if (key?.Properties.Count != 1) throw new InvalidOperationException("Automatic preconditions require one primary-key property.");
        var value = entry.Property(key.Properties[0].Name).CurrentValue;
        if (value is Guid guid)
            return Guid.TryParse(routeKey, out var parsed) && guid == parsed;
        return string.Equals(Convert.ToString(value, CultureInfo.InvariantCulture), routeKey, StringComparison.Ordinal);
    }
}
