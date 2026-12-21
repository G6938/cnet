namespace Cnet.Benchmarks;

internal static class LegacyV17
{
    internal sealed record ParsedCommand(string Name, string Arguments);

    public static bool TryParse(string? text, out ParsedCommand command)
    {
        command = null!;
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

        command = new ParsedCommand(name.ToLowerInvariant(), arguments);
        return true;
    }

    public static bool TryMatch(
        Dictionary<string, Func<string, string, Task>> commands,
        string? text,
        out Func<string, string, Task> handler,
        out string name,
        out string arguments)
    {
        handler = null!;
        name = string.Empty;
        arguments = string.Empty;

        if (!TryParse(text, out var command) || !commands.TryGetValue(command.Name, out var matched))
        {
            return false;
        }

        handler = matched;
        name = command.Name;
        arguments = command.Arguments;
        return true;
    }

    public static bool TryMatchCallback(
        List<(string Prefix, Func<string, Task> Handler)> callbacks,
        string data,
        out Func<string, Task> handler,
        out string payload)
    {
        foreach (var (prefix, candidate) in callbacks)
        {
            if (data.StartsWith(prefix, StringComparison.Ordinal))
            {
                handler = candidate;
                payload = data[prefix.Length..];
                return true;
            }
        }

        handler = null!;
        payload = string.Empty;
        return false;
    }
}
