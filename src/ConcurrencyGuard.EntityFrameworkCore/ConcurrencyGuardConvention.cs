using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace ConcurrencyGuard.EntityFrameworkCore;

internal sealed class ConcurrencyGuardConventionSetPlugin(IDatabaseProvider provider) : IConventionSetPlugin
{
    public ConventionSet ModifyConventions(ConventionSet conventionSet)
    {
        if (provider.Name == "Microsoft.EntityFrameworkCore.SqlServer")
            conventionSet.ModelFinalizingConventions.Add(new ConcurrencyGuardConvention());
        return conventionSet;
    }
}

internal sealed class ConcurrencyGuardConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var entity in modelBuilder.Metadata.GetEntityTypes())
        {
            if (!typeof(IConcurrencyEntity).IsAssignableFrom(entity.ClrType) || entity.IsOwned()) continue;
            if (entity.GetProperties().Any(property => property.IsConcurrencyToken)) continue;
            var existing = entity.FindProperty("RowVersion");
            if (existing is not null && (existing.IsShadowProperty() || existing.ClrType != typeof(byte[])))
                throw new InvalidOperationException($"{entity.DisplayName()}.RowVersion conflicts with the required byte[] concurrency mapping.");
            var propertyBuilder = entity.Builder.Property(typeof(byte[]), "RowVersion");
            if (propertyBuilder is null || propertyBuilder.IsConcurrencyToken(true) is null ||
                propertyBuilder.ValueGenerated(ValueGenerated.OnAddOrUpdate) is null)
                throw new InvalidOperationException($"Cannot configure a shadow RowVersion for {entity.DisplayName()}.");
        }
    }
}
