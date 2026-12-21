using System.Globalization;
using Cnet.Throttling;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Cnet.Redis;

public sealed class RedisOutboundThrottle(
    IConnectionMultiplexer connection,
    IOptions<CnetRedisOptions> redisOptions,
    IOptions<Cnet.CnetOptions> cnetOptions) : IOutboundThrottle
{
    private const string ReserveScript = """
        local time = redis.call('TIME')
        local now = tonumber(time[1]) * 1000 + math.floor(tonumber(time[2]) / 1000)
        local interval = tonumber(ARGV[1])
        local limit = tonumber(ARGV[2])
        local chatWait = 0
        if interval > 0 then
            local last = tonumber(redis.call('GET', KEYS[1]) or '0')
            chatWait = interval - (now - last)
        end
        local count = tonumber(redis.call('GET', KEYS[2]) or '0')
        local ttl = redis.call('PTTL', KEYS[2])
        local fresh = ttl <= 0
        if fresh then
            count = 0
            ttl = 1000
        end
        local globalWait = 0
        if count >= limit then
            globalWait = ttl
        end
        if chatWait > 0 or globalWait > 0 then
            return math.max(chatWait, globalWait, 10)
        end
        if fresh then
            redis.call('SET', KEYS[2], '1', 'PX', 1000)
        else
            redis.call('INCR', KEYS[2])
        end
        if interval > 0 then
            redis.call('SET', KEYS[1], tostring(now), 'PX', math.floor(interval * 2))
        end
        return -1
        """;

    public async Task WaitAsync(long chatId, CancellationToken cancellationToken = default)
    {
        var options = cnetOptions.Value;
        if (!options.EnableOutboundThrottle)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var database = connection.GetDatabase();
        var prefix = redisOptions.Value.KeyPrefix;
        var chatKey = prefix + ":{throttle}:chat:" + chatId.ToString(CultureInfo.InvariantCulture);
        var globalKey = prefix + ":{throttle}:global";

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var wait = (long)await database.ScriptEvaluateAsync(
                ReserveScript,
                [chatKey, globalKey],
                [options.OutboundPerChatIntervalMilliseconds, options.OutboundGlobalPerSecond]).ConfigureAwait(false);

            if (wait < 0)
            {
                return;
            }

            await Task.Delay((int)Math.Clamp(wait, 1, 1000), cancellationToken).ConfigureAwait(false);
        }
    }
}
