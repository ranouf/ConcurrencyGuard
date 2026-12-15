using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ConcurrencyGuard.EntityFrameworkCore;

/// <summary>Checks an HTTP precondition against EF Core's original concurrency token before writing.</summary>
public sealed class ConcurrencySaveChangesInterceptor(
    IConcurrencyPreconditionAccessor accessor,
    IConcurrencyGuardInterceptorDispatcher observers) : SaveChangesInterceptor
{
    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Validate(eventData.Context);
        NotifySaving(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Validate(eventData.Context);
        return NotifySavingAsync(eventData.Context, result, cancellationToken);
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
            .Where(entry => entry.Entity is IConcurrencyEntity &&
                            (entry.State is EntityState.Modified or EntityState.Deleted ||
                             (precondition.PostAuto && entry.State == EntityState.Added &&
                              precondition.EntityType.IsAssignableFrom(entry.Metadata.ClrType))))
            .ToArray();
        if (precondition.ContextType != db.GetType())
        {
            if (db.ChangeTracker.Entries().Any(IsProtectedChange))
                throw new InvalidOperationException("The request modifies a protected entity in a different DbContext; explicit resource coordination is required.");
            return;
        }
        if (precondition.Saved) throw new InvalidOperationException("A second protected SaveChanges in one request is not supported.");
        if (candidates.Length == 0) return;
        if (candidates.Length != 1)
            throw new InvalidOperationException("The request modifies multiple protected entities; explicitly identify the resource before saving.");
        var target = candidates[0];
        if (precondition.Key is null && (!precondition.PostAuto || target.State != EntityState.Added))
            throw new InvalidOperationException("A modified protected resource requires a primary key in the route.");
        if (precondition.Key is null && db.ChangeTracker.Entries().Count(entry =>
                precondition.EntityType.IsAssignableFrom(entry.Metadata.ClrType) && entry.State != EntityState.Detached) != 1)
            throw new InvalidOperationException("A creation POST requires exactly one tracked resource of the declared type.");
        if (!precondition.EntityType.IsAssignableFrom(target.Metadata.ClrType) ||
            (precondition.Key is not null && !KeyMatches(target, precondition.Key)))
            throw new InvalidOperationException("The modified entity does not match the resource identified by the HTTP route.");

        if (precondition.PostAuto && target.State == EntityState.Added)
        {
            precondition.MarkEvaluated(target.Entity);
            if (precondition.Tags is not null)
                throw new ConcurrencyPreconditionException(412, "If-Match cannot create a missing resource.");
            return;
        }

        if (target.State == EntityState.Added)
            throw new ConcurrencyPreconditionException(412, "If-Match cannot create a missing resource.");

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

    private void NotifySaving(DbContext? db)
    {
        if (db is null) return;
        var configured = observers.ForContext(db.GetType());
        if (configured.Count == 0) return;
        foreach (var entry in db.ChangeTracker.Entries().Where(IsProtectedChange))
        {
            var context = SaveContext(db, entry);
            foreach (var interceptor in configured) interceptor.OnSavingChanges(context);
        }
    }

    private async ValueTask<InterceptionResult<int>> NotifySavingAsync(
        DbContext? db, InterceptionResult<int> result, CancellationToken cancellationToken)
    {
        if (db is null) return result;
        var configured = observers.ForContext(db.GetType());
        if (configured.Count == 0) return result;
        foreach (var entry in db.ChangeTracker.Entries().Where(IsProtectedChange))
        {
            var context = SaveContext(db, entry);
            foreach (var interceptor in configured)
                await interceptor.OnSavingChangesAsync(context, cancellationToken).ConfigureAwait(false);
        }
        return result;
    }

    private static bool IsProtectedChange(EntityEntry entry) =>
        entry.Entity is IConcurrencyEntity && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted;

    private ConcurrencySaveContext SaveContext(DbContext db, EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey();
        var resourceKey = key?.Properties.Count == 1
            ? Convert.ToString(entry.Property(key.Properties[0].Name).CurrentValue, CultureInfo.InvariantCulture)
            : null;
        var precondition = accessor.Current;
        var hasPrecondition = precondition?.ContextType == db.GetType() && ReferenceEquals(precondition.Entity, entry.Entity);
        var originalTag = hasPrecondition ? ConcurrencyTokenResolver.GetOriginalETag(entry) : (ETag?)null;
        return new ConcurrencySaveContext(db.GetType(), entry.Metadata.ClrType, resourceKey,
            entry.State.ToString(), originalTag, hasPrecondition);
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
