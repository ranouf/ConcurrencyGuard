namespace ConcurrencyGuard.AspNetCore;

/// <summary>Explicitly associates a response object with a verified concurrency token.</summary>
public interface IETagAssociation
{
    /// <summary>Associates one exact response instance with a token obtained by the application.</summary>
    void Associate(object response, object token);

    /// <summary>Associates one exact response instance with an already validated entity tag.</summary>
    void Associate(object response, ETag tag);

    /// <summary>Attempts to resolve a previously associated tag.</summary>
    bool TryGet(object response, out ETag tag);
}
