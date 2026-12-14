using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace ConcurrencyGuard.EntityFrameworkCore;

/// <summary>EF Core registration for ConcurrencyGuard.</summary>
public static class DbContextOptionsBuilderExtensions
{
    /// <summary>Reports whether ConcurrencyGuard was installed in these context options.</summary>
    public static bool HasConcurrencyGuard(this DbContextOptions options) =>
        options.FindExtension<ConcurrencyGuardOptionsExtension>() is not null;

    /// <summary>Reports whether the runtime SaveChanges interceptor was installed.</summary>
    public static bool HasConcurrencyGuardInterceptor(this DbContextOptions options) =>
        options.FindExtension<ConcurrencyGuardOptionsExtension>()?.HasInterceptor == true;

    /// <summary>Installs the EF model convention for an independent design-time DbContext factory.</summary>
    public static DbContextOptionsBuilder UseConcurrencyGuard(this DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Options.HasConcurrencyGuard())
            ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new ConcurrencyGuardOptionsExtension(false));
        return options;
    }

    /// <summary>Installs the convention and SaveChanges interceptor in this context's options.</summary>
    public static DbContextOptionsBuilder UseConcurrencyGuard(this DbContextOptionsBuilder options, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);
        if (options.Options.HasConcurrencyGuardInterceptor()) return options;
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new ConcurrencyGuardOptionsExtension(true));
        options.AddInterceptors(services.GetRequiredService<ConcurrencySaveChangesInterceptor>());
        return options;
    }
}
