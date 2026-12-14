using System.Globalization;

namespace ConcurrencyGuard;

/// <summary>A parsed HTTP entity tag.</summary>
public readonly record struct ETag(string OpaqueValue, bool IsWeak = false)
{
    /// <summary>Formats a strong tag from a database concurrency token.</summary>
    public static ETag FromToken(object token) => token switch
    {
        byte[] bytes => new ETag(Convert.ToBase64String(bytes)),
        Guid value => new ETag(value.ToString("D", CultureInfo.InvariantCulture)),
        long value => new ETag(value.ToString(CultureInfo.InvariantCulture)),
        int value => new ETag(value.ToString(CultureInfo.InvariantCulture)),
        string value when IsValidOpaque(value) => new ETag(value),
        _ => throw new NotSupportedException($"Concurrency token type '{token.GetType()}' is not supported.")
    };

    /// <summary>Parses one HTTP entity tag.</summary>
    public static ETag Parse(string value)
    {
        if (!TryParse(value, out var tag)) throw new FormatException("The ETag is malformed.");
        return tag;
    }

    /// <summary>Attempts to parse one HTTP entity tag.</summary>
    public static bool TryParse(string? value, out ETag tag)
    {
        tag = default;
        if (value is null) return false;
        var text = value.Trim();
        var weak = text.StartsWith("W/", StringComparison.Ordinal);
        if (weak) text = text[2..];
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"') return false;
        var opaque = text[1..^1];
        if (!IsValidOpaque(opaque)) return false;
        tag = new ETag(opaque, weak);
        return true;
    }

    /// <summary>Uses RFC 9110 strong comparison.</summary>
    public bool StrongEquals(ETag other) => !IsWeak && !other.IsWeak && OpaqueValue == other.OpaqueValue;

    /// <summary>Uses RFC 9110 weak comparison.</summary>
    public bool WeakEquals(ETag other) => OpaqueValue == other.OpaqueValue;

    /// <inheritdoc />
    public override string ToString() => (IsWeak ? "W/" : string.Empty) + '"' + OpaqueValue + '"';

    private static bool IsValidOpaque(string value) => value.All(c => c == '!' || c >= '#' && c <= '~' || c >= '\u0080');
}
