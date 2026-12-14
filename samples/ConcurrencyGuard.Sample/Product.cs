using ConcurrencyGuard;

namespace ConcurrencyGuard.Sample;

public sealed class Product : IConcurrencyEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
