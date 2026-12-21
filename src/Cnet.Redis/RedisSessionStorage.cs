using Cnet.Sessions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Cnet.Redis;

public sealed class RedisSessionStorage(IConnectionMultiplexer connection, IOptions<CnetRedisOptions> options)
    : ISessionStorage
{
    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = await connection.GetDatabase().StringGetAsync(Prefixed(key)).ConfigureAwait(false);
        return value.IsNullOrEmpty ? null : value.ToString();
    }

    public async Task SetAsync(string key, string value, TimeSpan? lifetime = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await connection.GetDatabase()
            .StringSetAsync(Prefixed(key), value, lifetime ?? options.Value.SessionLifetime)
            .ConfigureAwait(false);
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await connection.GetDatabase().KeyDeleteAsync(Prefixed(key)).ConfigureAwait(false);
    }

    public async Task UpdateAsync(
        string key,
        Func<string?, string?> update,
        TimeSpan? lifetime = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        var database = connection.GetDatabase();
        var redisKey = Prefixed(key);
        var expires = lifetime ?? options.Value.SessionLifetime;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var current = await database.StringGetAsync(redisKey).ConfigureAwait(false);
            var exists = !current.IsNull;
            var currentText = exists ? current.ToString() : null;
            var next = update(currentText);

            var transaction = database.CreateTransaction();
            if (exists)
            {
                _ = transaction.AddCondition(Condition.StringEqual(redisKey, current));
            }
            else
            {
                _ = transaction.AddCondition(Condition.KeyNotExists(redisKey));
            }

            if (next is null)
            {
                _ = transaction.KeyDeleteAsync(redisKey);
            }
            else
            {
                _ = transaction.StringSetAsync(redisKey, next, expires);
            }

            if (await transaction.ExecuteAsync().ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private string Prefixed(string key) => options.Value.KeyPrefix + ":" + key;
}
