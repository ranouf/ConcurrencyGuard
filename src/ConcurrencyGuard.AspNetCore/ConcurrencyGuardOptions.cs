namespace ConcurrencyGuard.AspNetCore;

/// <summary>Optional ConcurrencyGuard services configured during application startup.</summary>
public sealed class ConcurrencyGuardOptions
{
    private readonly List<Type> _interceptors = [];

    internal IReadOnlyList<Type> Interceptors => _interceptors;

    /// <summary>Adds a scoped, observation-only interceptor for this DbContext.</summary>
    public ConcurrencyGuardOptions AddInterceptor<TInterceptor>() where TInterceptor : class, IConcurrencyGuardInterceptor
    {
        if (!_interceptors.Contains(typeof(TInterceptor))) _interceptors.Add(typeof(TInterceptor));
        return this;
    }
}
