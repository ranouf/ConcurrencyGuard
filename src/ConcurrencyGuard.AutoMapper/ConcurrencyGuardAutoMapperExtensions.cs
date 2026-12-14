using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ConcurrencyGuard.AutoMapper;

/// <summary>Registers the optional AutoMapper mapping action.</summary>
public static class ConcurrencyGuardAutoMapperExtensions
{
    /// <summary>Enables AfterMap actions for tracked source entities and marker DTOs.</summary>
    public static IServiceCollection AddConcurrencyGuardAutoMapper(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddTransient(typeof(ConcurrencyGuardMappingAction<,,>));
        return services;
    }
}
