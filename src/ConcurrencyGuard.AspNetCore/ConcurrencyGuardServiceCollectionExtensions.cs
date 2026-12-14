using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Registers request-scoped concurrency services and MVC filters.</summary>
public static class ConcurrencyGuardServiceCollectionExtensions
{
    /// <summary>Registers ConcurrencyGuard services for one scoped DbContext. Call UseConcurrencyGuard in that context's options callback.</summary>
    public static IServiceCollection AddConcurrencyGuard<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RegistrationMarker<TContext>))) return services;
        services.AddSingleton<RegistrationMarker<TContext>>();
        var registry = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(ConcurrencyContextRegistry))?.ImplementationInstance as ConcurrencyContextRegistry;
        if (registry is null)
        {
            registry = new ConcurrencyContextRegistry();
            services.AddSingleton(registry);
        }
        registry.Add(typeof(TContext));
        services.TryAddScoped<ConcurrencyRequestState>();
        services.TryAddScoped<IETagAssociation, ETagAssociation>();
        services.TryAddScoped<IConcurrencyPreconditionAccessor>(sp => sp.GetRequiredService<ConcurrencyRequestState>());
        services.TryAddScoped<ConcurrencySaveChangesInterceptor>();
        services.AddScoped<ConcurrencyMvcFilter<TContext>>();
        services.AddSingleton<IHostedService, ConcurrencyGuardStartupValidator<TContext>>();
        services.Configure<MvcOptions>(options => options.Filters.AddService<ConcurrencyMvcFilter<TContext>>());
        return services;
    }

    private sealed class RegistrationMarker<TContext> where TContext : DbContext;
}
