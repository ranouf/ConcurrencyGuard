using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ConcurrencyGuard.EntityFrameworkCore;

/// <summary>Reads mapped concurrency tokens from tracked EF Core entries.</summary>
public static class ConcurrencyTokenResolver
{
    /// <summary>Returns the sole token property or fails on ambiguous mappings.</summary>
    public static IProperty GetTokenProperty(EntityEntry entry)
    {
        var tokens = entry.Metadata.GetProperties().Where(property => property.IsConcurrencyToken).ToArray();
        return tokens.Length switch
        {
            1 => tokens[0],
            0 => throw new InvalidOperationException($"{entry.Metadata.DisplayName()} has no mapped concurrency token."),
            _ => throw new InvalidOperationException($"{entry.Metadata.DisplayName()} has multiple concurrency tokens; explicit ETag association is required.")
        };
    }

    /// <summary>Reads the original token used by EF Core in its update predicate.</summary>
    public static ETag GetOriginalETag(EntityEntry entry)
    {
        var token = entry.Property(GetTokenProperty(entry).Name).OriginalValue;
        return ToETag(token);
    }

    /// <summary>Reads the current token, including its refreshed database-generated value.</summary>
    public static ETag GetCurrentETag(EntityEntry entry)
    {
        var token = entry.Property(GetTokenProperty(entry).Name).CurrentValue;
        return ToETag(token);
    }

    private static ETag ToETag(object? token)
    {
        if (token is null || token is byte[] { Length: 0 })
            throw new InvalidOperationException("The tracked entity has no trustworthy concurrency token. Shadow values are unavailable on detached or no-tracking entities.");
        return ETag.FromToken(token);
    }
}
