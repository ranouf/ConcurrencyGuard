namespace ConcurrencyGuard;

/// <summary>A validated If-Match or If-None-Match header value.</summary>
public sealed class ETagSet
{
    private ETagSet(bool wildcard, IReadOnlyList<ETag> tags)
    {
        IsWildcard = wildcard;
        Tags = tags;
    }

    /// <summary>Whether the field value is the wildcard.</summary>
    public bool IsWildcard { get; }

    /// <summary>Entity tags in the field value.</summary>
    public IReadOnlyList<ETag> Tags { get; }

    /// <summary>Parses a list of entity tags or a wildcard.</summary>
    public static ETagSet Parse(string value)
    {
        var input = value.Trim();
        if (input == "*") return new ETagSet(true, []);
        var tags = new List<ETag>();
        var index = 0;
        while (index < input.Length)
        {
            while (index < input.Length && (input[index] == ' ' || input[index] == '\t')) index++;
            var start = index;
            if (input.AsSpan(index).StartsWith("W/", StringComparison.Ordinal)) index += 2;
            if (index >= input.Length || input[index++] != '"') throw new FormatException("The ETag list is malformed.");
            while (index < input.Length && input[index] != '"') index++;
            if (index >= input.Length) throw new FormatException("The ETag list is malformed.");
            index++;
            if (!ETag.TryParse(input[start..index], out var tag)) throw new FormatException("The ETag list is malformed.");
            tags.Add(tag);
            while (index < input.Length && (input[index] == ' ' || input[index] == '\t')) index++;
            if (index == input.Length) break;
            if (input[index++] != ',' || string.IsNullOrWhiteSpace(input[index..])) throw new FormatException("The ETag list is malformed.");
        }
        if (tags.Count == 0) throw new FormatException("The ETag list is empty.");
        return new ETagSet(false, tags);
    }

    /// <summary>Checks a strong If-Match precondition.</summary>
    public bool MatchesStrong(ETag current) => IsWildcard || Tags.Any(tag => tag.StrongEquals(current));

    /// <summary>Checks a weak If-None-Match precondition.</summary>
    public bool MatchesWeak(ETag current) => IsWildcard || Tags.Any(tag => tag.WeakEquals(current));
}
