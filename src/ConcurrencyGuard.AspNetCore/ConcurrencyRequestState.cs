namespace ConcurrencyGuard.AspNetCore;

internal sealed class ConcurrencyRequestState : IConcurrencyPreconditionAccessor
{
    public ConcurrencyPrecondition? Current { get; private set; }

    public void Set(ConcurrencyPrecondition value)
    {
        if (Current is not null) throw new InvalidOperationException("Only one protected resource per request is supported.");
        Current = value;
    }
}
