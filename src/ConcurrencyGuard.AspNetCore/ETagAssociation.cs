namespace ConcurrencyGuard.AspNetCore;

internal sealed class ETagAssociation : IETagAssociation
{
    private readonly Dictionary<object, ETag> _tags = new(ReferenceEqualityComparer.Instance);

    public void Associate(object response, object token)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(token);
        var tag = ETag.FromToken(token);
        if (_tags.TryGetValue(response, out var existing) && existing != tag)
            throw new InvalidOperationException("The response object was associated with conflicting ETags.");
        _tags[response] = tag;
    }

    public bool TryGet(object response, out ETag tag) => _tags.TryGetValue(response, out tag);
}
