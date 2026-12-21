using System.Collections.Concurrent;
using Telegram.Bot.Types;

namespace Cnet.Albums;

public sealed class InMemoryAlbumStore : IAlbumStore
{
    private readonly ConcurrentDictionary<AlbumKey, Pending> _groups = new();

    public ValueTask AddAsync(Message message, TimeSpan flushDelay, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();

        var key = new AlbumKey(message.Chat.Id, message.MediaGroupId ?? string.Empty);
        var dueAt = Environment.TickCount64 + (long)flushDelay.TotalMilliseconds;

        while (true)
        {
            var pending = _groups.GetOrAdd(key, static _ => new Pending());
            lock (pending)
            {
                if (pending.Removed)
                {
                    continue;
                }

                pending.Messages.Add(message);
                pending.DueAtTicks = dueAt;
                return ValueTask.CompletedTask;
            }
        }
    }

    public ValueTask<IReadOnlyList<IReadOnlyList<Message>>> CollectDueAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var now = Environment.TickCount64;
        var due = new List<IReadOnlyList<Message>>();

        foreach (var pair in _groups)
        {
            var pending = pair.Value;
            lock (pending)
            {
                if (pending.Removed || pending.Messages.Count == 0 || now < pending.DueAtTicks)
                {
                    continue;
                }

                if (!((ICollection<KeyValuePair<AlbumKey, Pending>>)_groups).Remove(pair))
                {
                    continue;
                }

                pending.Removed = true;
                due.Add(pending.Messages.OrderBy(static message => message.Id).ToArray());
            }
        }

        return ValueTask.FromResult<IReadOnlyList<IReadOnlyList<Message>>>(due);
    }

    private readonly record struct AlbumKey(long ChatId, string MediaGroupId);

    private sealed class Pending
    {
        public List<Message> Messages { get; } = [];

        public long DueAtTicks { get; set; }

        public bool Removed { get; set; }
    }
}
