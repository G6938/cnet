using System.Globalization;
using Cnet.Pipeline;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Cnet.Redis;

public sealed class RedisInboundRateLimiter : IInboundRateLimiter
{
    private const string Script = """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then
            redis.call('PEXPIRE', KEYS[1], 60000)
        end
        return count
        """;

    private readonly int _updatesPerMinutePerUser;
    private readonly IConnectionMultiplexer _connection;
    private readonly IOptions<CnetRedisOptions> _options;

    public RedisInboundRateLimiter(
        int updatesPerMinutePerUser,
        IConnectionMultiplexer connection,
        IOptions<CnetRedisOptions> options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(updatesPerMinutePerUser, 1);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);

        _updatesPerMinutePerUser = updatesPerMinutePerUser;
        _connection = connection;
        _options = options;
    }

    public async ValueTask<bool> TryRegisterAsync(long userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var key = _options.Value.KeyPrefix + ":ratelimit:" + userId.ToString(CultureInfo.InvariantCulture);
        var count = (long)await _connection.GetDatabase()
            .ScriptEvaluateAsync(Script, [key])
            .ConfigureAwait(false);

        return count <= _updatesPerMinutePerUser;
    }
}
