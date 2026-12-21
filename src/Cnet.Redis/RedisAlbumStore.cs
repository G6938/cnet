using System.Text.Json;
using Cnet.Albums;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Redis;

public sealed class RedisAlbumStore(IConnectionMultiplexer connection, IOptions<CnetRedisOptions> options)
    : IAlbumStore
{
    private const string AddScript = """
        redis.call('RPUSH', KEYS[1], ARGV[1])
        redis.call('EXPIRE', KEYS[1], 300)
        redis.call('ZADD', KEYS[2], ARGV[2], ARGV[3])
        return 1
        """;

    private const string ClaimScript = """
        local due = redis.call('ZRANGEBYSCORE', KEYS[1], '-inf', ARGV[1], 'LIMIT', 0, ARGV[2])
        if #due == 0 then
            return {}
        end
        local result = {}
        for i = 1, #due do
            local groupKey = due[i]
            local itemsKey = ARGV[3] .. groupKey
            local items = redis.call('LRANGE', itemsKey, 0, -1)
            redis.call('DEL', itemsKey)
            redis.call('ZREM', KEYS[1], groupKey)
            result[#result + 1] = #items
            for j = 1, #items do
                result[#result + 1] = items[j]
            end
        end
        return result
        """;

    public async ValueTask AddAsync(Message message, TimeSpan flushDelay, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();

        var groupKey = message.Chat.Id + ":" + message.MediaGroupId;
        var database = connection.GetDatabase();
        var payload = JsonSerializer.Serialize(message, JsonBotSerializerContext.Default.Message);
        var dueAt = DateTimeOffset.UtcNow.Add(flushDelay).ToUnixTimeMilliseconds();

        await database.ScriptEvaluateAsync(
            AddScript,
            [ItemsKey(groupKey), DueKey()],
            [payload, dueAt, groupKey]).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<IReadOnlyList<Message>>> CollectDueAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var database = connection.GetDatabase();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var raw = await database.ScriptEvaluateAsync(
            ClaimScript,
            [DueKey()],
            [now, 16, ItemsKeyPrefix()]).ConfigureAwait(false);

        var result = (RedisResult[]?)raw;
        if (result is null || result.Length == 0)
        {
            return [];
        }

        var albums = new List<IReadOnlyList<Message>>();
        var index = 0;
        while (index < result.Length)
        {
            if (!int.TryParse(result[index].ToString(), out var count) || count < 0)
            {
                break;
            }

            index++;
            var messages = new List<Message>(count);
            for (var i = 0; i < count && index < result.Length; i++, index++)
            {
                try
                {
                    var message = JsonSerializer.Deserialize(result[index].ToString(), JsonBotSerializerContext.Default.Message);
                    if (message is not null)
                    {
                        messages.Add(message);
                    }
                }
                catch (JsonException)
                {
                }
            }

            if (messages.Count > 0)
            {
                messages.Sort(static (left, right) => left.Id.CompareTo(right.Id));
                albums.Add(messages);
            }
        }

        return albums;
    }

    private string ItemsKeyPrefix() => options.Value.KeyPrefix + ":{album}:items:";

    private string ItemsKey(string groupKey) => ItemsKeyPrefix() + groupKey;

    private string DueKey() => options.Value.KeyPrefix + ":{album}:due";
}
