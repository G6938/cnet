namespace Cnet.Routing;

public readonly ref struct ParsedCommand
{
    private readonly ReadOnlySpan<char> _text;
    private readonly int _nameStart;
    private readonly int _nameLength;
    private readonly int _argumentsStart;

    internal ParsedCommand(ReadOnlySpan<char> text, int nameStart, int nameLength, int argumentsStart)
    {
        _text = text;
        _nameStart = nameStart;
        _nameLength = nameLength;
        _argumentsStart = argumentsStart;
    }

    public bool HasValue => _nameLength > 0;

    public ReadOnlySpan<char> NameSpan => _text.Slice(_nameStart, _nameLength);

    public ReadOnlySpan<char> ArgumentsSpan => _text[_argumentsStart..].TrimEnd();

    public string Name => NameSpan.ToString().ToLowerInvariant();

    public string Arguments => ArgumentsSpan.ToString();
}

public static class CommandParser
{
    public static bool TryParse(string? text, out ParsedCommand command)
        => TryParse(text.AsSpan(), out command);

    public static bool TryParse(ReadOnlySpan<char> text, out ParsedCommand command)
    {
        command = default;

        if (text.IsEmpty || text[0] != '/')
        {
            return false;
        }

        var body = text[1..];
        var separator = body.IndexOfAny(' ', '\t', '\n');
        var nameEnd = separator < 0 ? body.Length : separator;

        var mention = body[..nameEnd].IndexOf('@');
        if (mention >= 0)
        {
            nameEnd = mention;
        }

        if (nameEnd <= 0)
        {
            return false;
        }

        var argumentsStart = text.Length;
        if (separator >= 0)
        {
            var remainder = body[(separator + 1)..];
            var trimmed = remainder.TrimStart();
            argumentsStart = text.Length - trimmed.Length;
        }

        command = new ParsedCommand(text, 1, nameEnd, argumentsStart);
        return true;
    }
}
