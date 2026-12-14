namespace ConcurrencyGuard.AspNetCore;

internal sealed class ETagAssociation : IETagAssociation
{
    private readonly Dictionary<object, ETag> _tags = new(ReferenceEqualityComparer.Instance);

    public void Associate(object response, object token)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(token);
        Associate(response, ETag.FromToken(token));
    }

    public void Associate(object response, ETag tag)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (tag.IsWeak) throw new ArgumentException("A concurrency ETag must be strong.", nameof(tag));
        if (_tags.TryGetValue(response, out var existing) && existing != tag)
            throw new InvalidOperationException("The response object was associated with conflicting ETags.");
        _tags[response] = tag;
    }

    public bool TryGet(object response, out ETag tag) => _tags.TryGetValue(response, out tag);
}
