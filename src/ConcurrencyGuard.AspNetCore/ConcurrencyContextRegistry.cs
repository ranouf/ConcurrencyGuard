namespace ConcurrencyGuard.AspNetCore;

internal sealed class ConcurrencyContextRegistry
{
    private readonly HashSet<Type> _contexts = [];

    public int Count => _contexts.Count;

    public void Add(Type contextType) => _contexts.Add(contextType);
}
