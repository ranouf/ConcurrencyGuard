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
    /// <summary>Registers ConcurrencyGuard and optional scoped observers for one DbContext.</summary>
    public static IServiceCollection AddConcurrencyGuard<TContext>(this IServiceCollection services, Action<ConcurrencyGuardOptions> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.AddConcurrencyGuard<TContext>();
        var options = new ConcurrencyGuardOptions();
        configure(options);
        var registry = services.First(descriptor => descriptor.ServiceType == typeof(ConcurrencyGuardInterceptorRegistry)).ImplementationInstance as ConcurrencyGuardInterceptorRegistry
            ?? throw new InvalidOperationException("ConcurrencyGuard observer registration is unavailable.");
        foreach (var type in options.Interceptors)
        {
            var existing = services.LastOrDefault(descriptor => descriptor.ServiceType == type);
            if (existing is null) services.AddScoped(type, type);
            else if (existing.Lifetime != ServiceLifetime.Scoped)
                throw new InvalidOperationException($"{type.Name} must be scoped when used as a ConcurrencyGuard observer.");
            registry.Add(typeof(TContext), type);
        }
        return services;
    }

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
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(ConcurrencyGuardInterceptorRegistry)))
            services.AddSingleton(new ConcurrencyGuardInterceptorRegistry());
        services.TryAddScoped<ConcurrencyRequestState>();
        services.TryAddScoped<IConcurrencyGuardInterceptorDispatcher, ConcurrencyGuardInterceptorDispatcher>();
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
