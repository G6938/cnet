using Cnet.Albums;
using Cnet.Sessions;
using Telegram.Bot.Types.Enums;

namespace Cnet.Routing;

public sealed class CnetRouter
{
    private readonly object _gate = new();
    private (string Prefix, Func<CallbackContext, Task> Handler)[] _callbackRegistrations = [];
    private volatile RouteSnapshot _routes = RouteSnapshot.Empty;
    private Dictionary<string, Func<CommandContext, Task>>? _batchCommands;
    private List<(string Prefix, Func<CallbackContext, Task> Handler)>? _batchCallbacks;
    private readonly Dictionary<string, Func<CommandContext, Task>> _pendingCommands = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Prefix, Func<CallbackContext, Task> Handler)> _pendingCallbacks = [];
    private volatile bool _dirty;

    internal void RegisterBatch(IEnumerable<Action<CnetRouter>> registrations)
    {
        lock (_gate)
        {
            ApplyPendingLocked();
            _batchCommands = new(_routes.Commands.Handlers, StringComparer.OrdinalIgnoreCase);
            _batchCallbacks = [.. _callbackRegistrations];
            try
            {
                foreach (var registration in registrations)
                {
                    registration(this);
                }

                _callbackRegistrations = [.. _batchCallbacks];
                _routes = _routes.WithCommands(new CommandRoutes(_batchCommands))
                    .WithCallbacks(CallbackRouteTable.Build(_callbackRegistrations));
            }
            finally
            {
                _batchCommands = null;
                _batchCallbacks = null;
            }
        }
    }

    public void AddCommand(string command, Func<CommandContext, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(handler);

        var name = command.TrimStart('/');
        var mention = name.IndexOf('@', StringComparison.Ordinal);
        if (mention >= 0)
        {
            name = name[..mention];
        }

        lock (_gate)
        {
            if (_batchCommands is not null)
            {
                _batchCommands[name] = handler;
                return;
            }

            _pendingCommands[name] = handler;
            _dirty = true;
        }
    }

    public void AddCallback(string prefix, Func<CallbackContext, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            if (_batchCallbacks is not null)
            {
                _batchCallbacks.Add((prefix, handler));
                return;
            }

            _pendingCallbacks.Add((prefix, handler));
            _dirty = true;
        }
    }

    private void EnsurePendingApplied()
    {
        if (!_dirty)
        {
            return;
        }

        lock (_gate)
        {
            ApplyPendingLocked();
        }
    }

    /// <summary>
    /// Folds every deferred registration into one new snapshot. Callers hold <see cref="_gate"/>.
    /// One rebuild for N registrations keeps startup linear; rebuilding per registration made 1000
    /// callbacks cost 79 ms and 170 MB of garbage.
    /// </summary>
    private void ApplyPendingLocked()
    {
        if (!_dirty)
        {
            return;
        }

        var current = _routes;

        if (_pendingCommands.Count > 0)
        {
            var commands = new Dictionary<string, Func<CommandContext, Task>>(
                current.Commands.Handlers,
                StringComparer.OrdinalIgnoreCase);

            foreach (var pair in _pendingCommands)
            {
                commands[pair.Key] = pair.Value;
            }

            _pendingCommands.Clear();
            current = current.WithCommands(new CommandRoutes(commands));
        }

        if (_pendingCallbacks.Count > 0)
        {
            var registrations = new (string Prefix, Func<CallbackContext, Task> Handler)[
                _callbackRegistrations.Length + _pendingCallbacks.Count];

            _callbackRegistrations.CopyTo(registrations, 0);
            _pendingCallbacks.CopyTo(registrations, _callbackRegistrations.Length);
            _callbackRegistrations = registrations;
            _pendingCallbacks.Clear();
            current = current.WithCallbacks(CallbackRouteTable.Build(registrations));
        }

        _routes = current;
        _dirty = false;
    }

    public void AddMessageHandler(Func<MessageContext, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            var current = _routes;
            var handlers = new Func<MessageContext, Task>[current.MessageHandlers.Length + 1];
            current.MessageHandlers.CopyTo(handlers, 0);
            handlers[^1] = handler;
            _routes = current.WithMessageHandlers(handlers);
        }
    }

    public void AddStateHandler(string state, Func<MessageContext, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            var current = _routes;
            var handlers = new Dictionary<string, Func<MessageContext, Task>>(current.StateHandlers, StringComparer.Ordinal)
            {
                [state] = handler,
            };
            _routes = current.WithStateHandlers(handlers);
        }
    }

    public void AddAlbumHandler(Func<AlbumContext, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            var current = _routes;
            var handlers = new Func<AlbumContext, Task>[current.AlbumHandlers.Length + 1];
            current.AlbumHandlers.CopyTo(handlers, 0);
            handlers[^1] = handler;
            _routes = current.WithAlbumHandlers(handlers);
        }
    }

    public void AddUpdateHandler(UpdateType type, Func<UpdateContext, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            var current = _routes;
            var handlers = new (UpdateType Type, Func<UpdateContext, Task> Handler)[current.UpdateHandlers.Length + 1];
            current.UpdateHandlers.CopyTo(handlers, 0);
            handlers[^1] = (type, handler);
            _routes = current.WithUpdateHandlers(handlers);
        }
    }

    internal CommandContext? PrepareCommand(Telegram.Bot.Types.Update update, CnetClient client,
        IServiceProvider services, CancellationToken token)
    {
        EnsurePendingApplied();

        return update.CallbackQuery is null && update.Message is { From: not null } message
            && TryMatchCommand(_routes.Commands, message.Text, out var handler, out var name, out var arguments)
            ? new CommandContext(update, client, services, message, name, arguments, handler, token)
            : null;
    }

    public async Task RouteAsync(UpdateContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        EnsurePendingApplied();

        var routes = _routes;
        var update = context.Update;

        if (update.CallbackQuery is { } callbackQuery)
        {
            var data = callbackQuery.Data ?? string.Empty;
            if (routes.Callbacks.TryMatch(data.AsSpan(), out var callbackHandler, out var prefixLength))
            {
                var payload = new CallbackContext(context, callbackQuery, data, prefixLength);
                await callbackHandler!(payload).ConfigureAwait(false);
                return;
            }

            await context.Client.AnswerCallbackAsync(callbackQuery.Id, cancellationToken: context.CancellationToken)
                .ConfigureAwait(false);
        }

        if (update.Message is { From: not null } message)
        {
            if (TryMatchCommand(routes.Commands, message.Text, out var commandHandler, out var commandName, out var arguments))
            {
                await commandHandler(new CommandContext(context, message, commandName, arguments)).ConfigureAwait(false);
                return;
            }

            if (message.Text is null || !message.Text.StartsWith('/'))
            {
                var stateHandlers = routes.StateHandlers;
                if (stateHandlers.Count > 0)
                {
                    var state = await context.Session().GetStateAsync().ConfigureAwait(false);
                    if (state is not null && stateHandlers.TryGetValue(state, out var stateHandler))
                    {
                        await stateHandler(new MessageContext(context, message)).ConfigureAwait(false);
                        return;
                    }
                }

                var messageHandlers = routes.MessageHandlers;
                foreach (var handler in messageHandlers)
                {
                    await handler(new MessageContext(context, message)).ConfigureAwait(false);
                }

                if (messageHandlers.Length > 0)
                {
                    return;
                }
            }
        }

        foreach (var (type, handler) in routes.UpdateHandlers)
        {
            if (update.Type == type)
            {
                await handler(context).ConfigureAwait(false);
            }
        }
    }

    public async Task RouteAlbumAsync(AlbumContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var handlers = _routes.AlbumHandlers;
        foreach (var handler in handlers)
        {
            await handler(context).ConfigureAwait(false);
        }
    }

    private static bool TryMatchCommand(
        CommandRoutes commands,
        string? text,
        out Func<CommandContext, Task> handler,
        out string name,
        out string arguments)
    {
        handler = null!;
        name = string.Empty;
        arguments = string.Empty;

        if (!CommandParser.TryParse(text.AsSpan(), out var parsed) || !parsed.HasValue)
        {
            return false;
        }

        if (!commands.Lookup.TryGetValue(parsed.NameSpan, out var key, out var matched) || matched is null)
        {
            return false;
        }

        handler = matched;
        name = parsed.NameSpan.SequenceEqual(key) && !parsed.NameSpan.ContainsAnyInRange('A', 'Z') && System.Text.Ascii.IsValid(parsed.NameSpan)
            ? key : parsed.Name;
        arguments = parsed.Arguments;
        return true;
    }

    private sealed class RouteSnapshot(
        CommandRoutes commands,
        CallbackRouteTable callbacks,
        Func<MessageContext, Task>[] messageHandlers,
        Dictionary<string, Func<MessageContext, Task>> stateHandlers,
        Func<AlbumContext, Task>[] albumHandlers,
        (UpdateType Type, Func<UpdateContext, Task> Handler)[] updateHandlers)
    {
        public static readonly RouteSnapshot Empty = new(
            CommandRoutes.Empty,
            CallbackRouteTable.Build([]),
            [],
            new Dictionary<string, Func<MessageContext, Task>>(StringComparer.Ordinal),
            [],
            []);

        public CommandRoutes Commands { get; } = commands;

        public CallbackRouteTable Callbacks { get; } = callbacks;

        public Func<MessageContext, Task>[] MessageHandlers { get; } = messageHandlers;

        public Dictionary<string, Func<MessageContext, Task>> StateHandlers { get; } = stateHandlers;

        public Func<AlbumContext, Task>[] AlbumHandlers { get; } = albumHandlers;

        public (UpdateType Type, Func<UpdateContext, Task> Handler)[] UpdateHandlers { get; } = updateHandlers;

        public RouteSnapshot WithCommands(CommandRoutes value)
            => new(value, Callbacks, MessageHandlers, StateHandlers, AlbumHandlers, UpdateHandlers);

        public RouteSnapshot WithCallbacks(CallbackRouteTable value)
            => new(Commands, value, MessageHandlers, StateHandlers, AlbumHandlers, UpdateHandlers);

        public RouteSnapshot WithMessageHandlers(Func<MessageContext, Task>[] value)
            => new(Commands, Callbacks, value, StateHandlers, AlbumHandlers, UpdateHandlers);

        public RouteSnapshot WithStateHandlers(Dictionary<string, Func<MessageContext, Task>> value)
            => new(Commands, Callbacks, MessageHandlers, value, AlbumHandlers, UpdateHandlers);

        public RouteSnapshot WithAlbumHandlers(Func<AlbumContext, Task>[] value)
            => new(Commands, Callbacks, MessageHandlers, StateHandlers, value, UpdateHandlers);

        public RouteSnapshot WithUpdateHandlers((UpdateType Type, Func<UpdateContext, Task> Handler)[] value)
            => new(Commands, Callbacks, MessageHandlers, StateHandlers, AlbumHandlers, value);
    }

    private sealed class CommandRoutes(Dictionary<string, Func<CommandContext, Task>> handlers)
    {
        public static readonly CommandRoutes Empty = new(new Dictionary<string, Func<CommandContext, Task>>(StringComparer.OrdinalIgnoreCase));

        public Dictionary<string, Func<CommandContext, Task>> Handlers { get; } = handlers;

        public Dictionary<string, Func<CommandContext, Task>>.AlternateLookup<ReadOnlySpan<char>> Lookup { get; } =
            handlers.GetAlternateLookup<ReadOnlySpan<char>>();
    }
}
