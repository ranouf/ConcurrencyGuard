using Xunit;

namespace ConcurrencyGuard.Tests;

public sealed class CoreTests
{
    [Theory]
    [InlineData("\"abc\"", true)]
    [InlineData("W/\"abc\"", true)]
    [InlineData("abc", false)]
    [InlineData("\"a\"b\"", false)]
    [InlineData("\"a\",", false)]
    public void ETag_parser_validates_syntax(string input, bool expected) =>
        Assert.Equal(expected, ETag.TryParse(input, out _));

    [Fact]
    public void Strong_matching_rejects_weak_tags()
    {
        var current = new ETag("v1");
        Assert.False(ETagSet.Parse("W/\"v1\"").MatchesStrong(current));
        Assert.True(ETagSet.Parse("\"other\", \"v1\"").MatchesStrong(current));
        Assert.True(ETagSet.Parse("W/\"v1\"").MatchesWeak(current));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"v1\",")]
    [InlineData("\"v1\",  ")]
    [InlineData("*, \"v1\"")]
    [InlineData("W/abc")]
    public void ETag_list_rejects_malformed_values(string input) =>
        Assert.Throws<FormatException>(() => ETagSet.Parse(input));

    [Fact]
    public void Byte_token_round_trips_to_strong_tag()
    {
        var tag = ETag.FromToken(new byte[] { 0, 1, 255 });
        Assert.Equal("\"AAH/\"", tag.ToString());
        Assert.Equal(tag, ETag.Parse(tag.ToString()));
    }
}
