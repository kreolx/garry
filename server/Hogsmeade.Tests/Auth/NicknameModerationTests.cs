using Hogsmeade.Server.Modules.Auth;

namespace Hogsmeade.Tests.Auth;

public sealed class NicknameModerationTests
{
    private readonly NicknameModerator _moderator = new();

    [Theory]
    [InlineData("  Гарри   Поттер ", "Гарри Поттер")]
    [InlineData("Гарри Поттер", "Гарри Поттер")]
    [InlineData("Hermione", "Hermione")]
    [InlineData("\t Иван \n  Петров \r\n", "Иван Петров")]
    [InlineData("Гар\u200Bри\u200D Поттер", "Гарри Поттер")]
    [InlineData("Иван\u0000\u0007Иванов", "ИванИванов")]
    public void Validate_ValidNames_NormalizesAndAccepts(string raw, string expected)
    {
        var result = _moderator.Validate(raw);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.DisplayName);
        Assert.Null(result.Error);
        Assert.Null(result.Message);
    }

    [Fact]
    public void Validate_EmojiAndLongNames_TruncatesTo64WithoutSplittingSurrogatePairs()
    {
        var longCyrillic = _moderator.Validate(new string('А', 80));
        Assert.True(longCyrillic.IsValid);
        Assert.Equal(new string('А', 64), longCyrillic.DisplayName);

        var longEmoji = _moderator.Validate(string.Concat(Enumerable.Repeat("🧙", 40)));
        Assert.True(longEmoji.IsValid);
        Assert.Equal(64, longEmoji.DisplayName!.Length);
        Assert.Equal(string.Concat(Enumerable.Repeat("🧙", 32)), longEmoji.DisplayName);

        var exactBoundary = _moderator.Validate(new string('А', 62) + "🧙");
        Assert.True(exactBoundary.IsValid);
        Assert.Equal(new string('А', 62) + "🧙", exactBoundary.DisplayName);

        var splitBoundary = _moderator.Validate(new string('А', 63) + "🧙");
        Assert.True(splitBoundary.IsValid);
        Assert.Equal(new string('А', 63), splitBoundary.DisplayName);

        var spaceAndEmojiBoundary = _moderator.Validate(new string('Б', 63) + " 🧙");
        Assert.True(spaceAndEmojiBoundary.IsValid);
        Assert.Equal(new string('Б', 63), spaceAndEmojiBoundary.DisplayName);

        var loneSurrogates = _moderator.Validate("\uD800abc\uDC00");
        Assert.True(loneSurrogates.IsValid);
        Assert.Equal("abc", loneSurrogates.DisplayName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u0000\u0007\t\n\u001F")]
    [InlineData("\u200B\u200C\u200D")]
    public void Validate_EmptyOrControlOnly_ReturnsInvalidNickname(string? raw)
    {
        var result = _moderator.Validate(raw);

        Assert.False(result.IsValid);
        Assert.Null(result.DisplayName);
        Assert.Equal("invalid_nickname", result.Error);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Theory]
    [InlineData("хуй")]
    [InlineData("ХУЙ")]
    [InlineData("х у й")]
    [InlineData("xуй")]
    [InlineData("х.у.й")]
    [InlineData("f u c k")]
    [InlineData("5ука")]
    [InlineData("6лядь")]
    [InlineData("cyka")]
    [InlineData("fuck")]
    [InlineData("F U C K")]
    [InlineData("Гарри хуёвый")]
    public void Validate_ForbiddenVariants_ReturnsForbiddenNickname(string raw)
    {
        var result = _moderator.Validate(raw);

        Assert.False(result.IsValid);
        Assert.Null(result.DisplayName);
        Assert.Equal("forbidden_nickname", result.Error);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }
}
