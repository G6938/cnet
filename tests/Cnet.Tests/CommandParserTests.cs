using Cnet.Routing;

namespace Cnet.Tests;

public sealed class CommandParserTests
{
    [Theory]
    [InlineData("/start")]
    [InlineData("/START")]
    [InlineData("/Start@my_bot")]
    public void ParsesCommandNames(string text)
    {
        Assert.True(CommandParser.TryParse(text, out var command));
        Assert.Equal("start", command.Name);
        Assert.Equal(string.Empty, command.Arguments);
    }

    [Theory]
    [InlineData("/form Ada Lovelace", "form", "Ada Lovelace")]
    [InlineData("/form@my_bot   Ada  ", "form", "Ada")]
    [InlineData("/a b c", "a", "b c")]
    public void ParsesArguments(string text, string name, string arguments)
    {
        Assert.True(CommandParser.TryParse(text, out var command));
        Assert.Equal(name, command.Name);
        Assert.Equal(arguments, command.Arguments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("hello")]
    [InlineData(" /start")]
    [InlineData("/")]
    [InlineData("/@my_bot hi")]
    public void RejectsNonCommands(string? text)
    {
        Assert.False(CommandParser.TryParse(text, out var command));
        Assert.False(command.HasValue);
    }

    [Fact]
    public void ParsesWithoutAllocatingNameSlices()
    {
        ReadOnlySpan<char> text = "/shout hello there";

        Assert.True(CommandParser.TryParse(text, out var command));
        Assert.Equal("shout", command.NameSpan.ToString());
        Assert.Equal("hello there", command.ArgumentsSpan.ToString());
        Assert.True(command.NameSpan.SequenceEqual("shout"));
    }
}
