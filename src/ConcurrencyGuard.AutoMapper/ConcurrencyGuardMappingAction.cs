using AutoMapper;
using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ConcurrencyGuard.AutoMapper;

/// <summary>Associates a mapped marker DTO with the token of its exact tracked source entity.</summary>
public sealed class ConcurrencyGuardMappingAction<TSource, TDestination, TContext>(TContext db, IETagAssociation associations)
    : IMappingAction<TSource, TDestination>
    where TSource : class, IConcurrencyEntity
    where TDestination : class, IConcurrencyEntity
    where TContext : DbContext
{
    /// <inheritdoc />
    public void Process(TSource source, TDestination destination, ResolutionContext context)
    {
        var entries = db.ChangeTracker.Entries().Where(entry => ReferenceEquals(entry.Entity, source) && entry.State != EntityState.Detached).ToArray();
        if (entries.Length != 1)
            throw new InvalidOperationException("AutoMapper cannot associate an ETag because its source entity is not uniquely tracked by the configured DbContext. ProjectTo and no-tracking mappings require an explicit token projection.");
        associations.Associate(destination, ConcurrencyTokenResolver.GetCurrentETag(entries[0]));
    }
}
