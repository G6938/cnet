namespace Cnet.Routing;

internal sealed class CallbackRouteTable
{
    private static readonly CallbackRouteTable None = new([0, 0], [], [], [null]);

    private readonly int[] _edgeStart;
    private readonly char[] _edgeChar;
    private readonly int[] _edgeChild;
    private readonly Func<CallbackContext, Task>?[] _handlers;

    private CallbackRouteTable(
        int[] edgeStart,
        char[] edgeChar,
        int[] edgeChild,
        Func<CallbackContext, Task>?[] handlers)
    {
        _edgeStart = edgeStart;
        _edgeChar = edgeChar;
        _edgeChild = edgeChild;
        _handlers = handlers;
    }

    public static CallbackRouteTable Build(IReadOnlyList<(string Prefix, Func<CallbackContext, Task> Handler)> routes)
    {
        if (routes.Count == 0)
        {
            return None;
        }

        var children = new List<Dictionary<char, int>> { new() };
        var handlers = new List<Func<CallbackContext, Task>?> { null };

        foreach (var (prefix, handler) in routes)
        {
            var node = 0;
            foreach (var character in prefix)
            {
                if (!children[node].TryGetValue(character, out var next))
                {
                    next = children.Count;
                    children[node][character] = next;
                    children.Add([]);
                    handlers.Add(null);
                }

                node = next;
            }

            handlers[node] = handler;
        }

        var edgeStart = new int[children.Count + 1];
        for (var node = 0; node < children.Count; node++)
        {
            edgeStart[node + 1] = edgeStart[node] + children[node].Count;
        }

        var edgeChar = new char[edgeStart[^1]];
        var edgeChild = new int[edgeStart[^1]];

        for (var node = 0; node < children.Count; node++)
        {
            var target = edgeStart[node];
            foreach (var pair in children[node].OrderBy(static pair => pair.Key))
            {
                edgeChar[target] = pair.Key;
                edgeChild[target] = pair.Value;
                target++;
            }
        }

        return new CallbackRouteTable(edgeStart, edgeChar, edgeChild, [.. handlers]);
    }

    public bool TryMatch(ReadOnlySpan<char> data, out Func<CallbackContext, Task>? handler, out int prefixLength)
    {
        var node = 0;
        handler = _handlers[0];
        prefixLength = 0;

        for (var index = 0; index < data.Length; index++)
        {
            var child = FindChild(node, data[index]);
            if (child < 0)
            {
                break;
            }

            node = child;
            if (_handlers[node] is { } candidate)
            {
                handler = candidate;
                prefixLength = index + 1;
            }
        }

        return handler is not null;
    }

    private int FindChild(int node, char value)
    {
        var low = _edgeStart[node];
        var high = _edgeStart[node + 1] - 1;

        while (low <= high)
        {
            var middle = (low + high) >> 1;
            var candidate = _edgeChar[middle];

            if (candidate == value)
            {
                return _edgeChild[middle];
            }

            if (candidate < value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return -1;
    }
}
