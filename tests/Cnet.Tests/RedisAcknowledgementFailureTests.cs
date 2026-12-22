using Cnet.Redis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Cnet.Tests;

public sealed class RedisAcknowledgementFailureTests(RedisFixture redis) : IClassFixture<RedisFixture>
{
    [SkippableFact]
    public async Task AcknowledgementFailureIsReportedToCaller()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        var options = Options.Create(new CnetRedisOptions
        {
            StreamName = "ack-failure",
            ConsumerGroup = "workers",
            KeyPrefix = "ack-failure",
        });
        await redis.Database.StreamCreateConsumerGroupAsync("ack-failure", "workers", StreamPosition.Beginning, createStream: true);
        await redis.Database.StreamAddAsync("ack-failure", [new NameValueEntry("u", "{\"update_id\":42,\"message\":{\"message_id\":1,\"date\":123,\"chat\":{\"id\":1,\"type\":\"private\"},\"text\":\"hi\"}}")]);
        using var channel = new RedisUpdateChannel(redis.Connection, options, NullLogger<RedisUpdateChannel>.Instance);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var lease = await channel.DequeueAsync(limit.Token);
        Assert.NotNull(lease);
        await redis.Connection.CloseAsync();
        await Assert.ThrowsAnyAsync<Exception>(async () => await lease.CompleteAsync(limit.Token));
    }
}
