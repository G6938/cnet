using System.Text;
using Cnet.Routing;

namespace Cnet.Tests;

public sealed class CommandParserEquivalenceTests
{
    [Fact]
    public void MatchesLegacyParserOnGeneratedInput()
    {
        var random = new Random(20261221);
        var compared = 0;

        for (var i = 0; i < 20_000; i++)
        {
            var text = Generate(random);

            var legacyMatched = LegacyTryParse(text, out var legacy);
            var matched = CommandParser.TryParse(text, out var command);

            Assert.Equal(legacyMatched, matched && command.HasValue);
            if (legacyMatched)
            {
                Assert.Equal(legacy.Name, command.Name);
                Assert.Equal(legacy.Arguments, command.Arguments);
                compared++;
            }
        }

        Assert.True(compared > 14_000, $"expected a meaningful sample, compared {compared}");
    }

    [Fact]
    public void DocumentsTheIntentionalBehaviourChanges()
    {
        Assert.True(CommandParser.TryParse("/start\tpayload", out var tabbed));
        Assert.Equal("start", tabbed.Name);
        Assert.Equal("payload", tabbed.Arguments);

        Assert.True(CommandParser.TryParse("/start\npayload", out var newlined));
        Assert.Equal("payload", newlined.Arguments);
    }

    private static string Generate(Random random)
    {
        var nameCharacters = "abcXYZ_@0123".ToCharArray();
        var argumentCharacters = "abc XYZ_ 0123".ToCharArray();
        var builder = new StringBuilder(24);

        if (random.Next(8) != 0)
        {
            builder.Append('/');
        }

        var nameLength = random.Next(0, 9);
        for (var c = 0; c < nameLength; c++)
        {
            builder.Append(nameCharacters[random.Next(nameCharacters.Length)]);
        }

        if (random.Next(2) == 0)
        {
            builder.Append(' ');
            var argumentLength = random.Next(0, 10);
            for (var c = 0; c < argumentLength; c++)
            {
                builder.Append(argumentCharacters[random.Next(argumentCharacters.Length)]);
            }

            builder.Append(' ', random.Next(0, 3));
        }

        return builder.ToString();
    }

    private static bool LegacyTryParse(string? text, out (string Name, string Arguments) command)
    {
        command = default;
        if (string.IsNullOrWhiteSpace(text) || text[0] != '/')
        {
            return false;
        }

        var body = text[1..];
        var spaceIndex = body.IndexOf(' ', StringComparison.Ordinal);
        var name = spaceIndex < 0 ? body : body[..spaceIndex];
        var arguments = spaceIndex < 0 ? string.Empty : body[(spaceIndex + 1)..].Trim();

        var mentionIndex = name.IndexOf('@', StringComparison.Ordinal);
        if (mentionIndex >= 0)
        {
            name = name[..mentionIndex];
        }

        if (name.Length == 0)
        {
            return false;
        }

        command = (name.ToLowerInvariant(), arguments);
        return true;
    }
}
