using Microsoft.Extensions.DependencyInjection;

namespace ConcurrencyGuard.AspNetCore;

internal sealed class ConcurrencyGuardInterceptorRegistry
{
    private readonly Dictionary<Type, List<Type>> _types = [];

    public void Add(Type dbContextType, Type interceptorType)
    {
        if (!_types.TryGetValue(dbContextType, out var types)) _types[dbContextType] = types = [];
        if (!types.Contains(interceptorType)) types.Add(interceptorType);
    }

    public IReadOnlyList<Type> ForContext(Type dbContextType) =>
        _types.TryGetValue(dbContextType, out var types) ? types : [];
}

internal sealed class ConcurrencyGuardInterceptorDispatcher(ConcurrencyGuardInterceptorRegistry registry, IServiceProvider services)
    : IConcurrencyGuardInterceptorDispatcher
{
    private readonly Dictionary<Type, IReadOnlyList<IConcurrencyGuardInterceptor>> _resolved = [];

    public IReadOnlyList<IConcurrencyGuardInterceptor> ForContext(Type dbContextType)
    {
        if (_resolved.TryGetValue(dbContextType, out var interceptors)) return interceptors;
        interceptors = registry.ForContext(dbContextType)
            .Select(type => (IConcurrencyGuardInterceptor)services.GetRequiredService(type))
            .ToArray();
        _resolved[dbContextType] = interceptors;
        return interceptors;
    }
}
