using System.Text.Json;
using Cnet.Albums;
using Cnet.Pipeline;
using Cnet.Redis;
using Cnet.Sessions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Tests;

public sealed class RedisTests(RedisFixture redis) : IClassFixture<RedisFixture>
{
    [SkippableFact]
    public async Task ChannelCountsDeliveriesInRedisSoTheAttemptCapSurvivesARestart()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var options = Options.Create(new CnetRedisOptions
        {
            StreamName = "attempts",
            ConsumerGroup = "workers",
            PendingClaimIdle = TimeSpan.FromMilliseconds(10),
            StreamMaxLength = 1000,
            KeyPrefix = "attempts",
        });
        await redis.Database.StreamCreateConsumerGroupAsync("attempts", "workers", StreamPosition.Beginning, createStream: true);
        await redis.Database.StreamAddAsync("attempts", [new NameValueEntry("u", SerializeUpdate(1))]);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // A first worker takes the update and never acknowledges it.
        using (var first = new RedisUpdateChannel(redis.Connection, options, NullLogger<RedisUpdateChannel>.Instance))
        {
            var lease = await WaitForLeaseAsync(first, cancellation);
            Assert.Equal(1, lease!.Attempts);
        }

        await Task.Delay(30);

        // A second worker, started from scratch — the in-memory count is gone, the Redis one is not.
        using var second = new RedisUpdateChannel(redis.Connection, options, NullLogger<RedisUpdateChannel>.Instance);
        var redelivered = await WaitForLeaseAsync(second, cancellation);

        Assert.Equal(2, redelivered!.Attempts);

        // The counter has to outlive the retry loop, so each delivery pushes its lifetime out.
        var counter = Assert.Single((string[])(await redis.Database.ExecuteAsync("KEYS", "attempts:attempt:*"))!);
        var lifetime = (long)await redis.Database.ExecuteAsync("PTTL", counter);
        Assert.InRange(lifetime, (long)CnetRedisLifetime.TotalMilliseconds - 60_000, (long)CnetRedisLifetime.TotalMilliseconds);

        await redelivered.CompleteAsync(CancellationToken.None);

        var keys = await redis.Database.ExecuteAsync("KEYS", "attempts:attempt:*");
        Assert.Empty((string[])keys!);
    }

    private static readonly TimeSpan CnetRedisLifetime = TimeSpan.FromHours(24);

    private static async Task<UpdateLease?> WaitForLeaseAsync(RedisUpdateChannel channel, CancellationTokenSource cancellation)
    {
        var started = Environment.TickCount64;
        while (Environment.TickCount64 - started < 8000)
        {
            var lease = await channel.DequeueAsync(cancellation.Token);
            if (lease is not null)
            {
                return lease;
            }
        }

        return null;
    }

    [SkippableFact]
    public async Task ChannelClaimsStalePendingAcrossAllPages()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var options = Options.Create(new CnetRedisOptions
        {
            StreamName = "updates",
            ConsumerGroup = "workers",
            PendingClaimIdle = TimeSpan.FromMilliseconds(10),
            StreamMaxLength = 1000,
        });
        var database = redis.Database;
        await database.StreamCreateConsumerGroupAsync("updates", "workers", StreamPosition.Beginning, createStream: true);

        for (var id = 1; id <= 150; id++)
        {
            await database.StreamAddAsync("updates", [new NameValueEntry("u", SerializeUpdate(id))]);
        }

        var read = 0;
        while (read < 150)
        {
            var batch = await database.StreamReadGroupAsync("updates", "workers", "other", StreamPosition.NewMessages, count: 150 - read);
            if (batch.Length == 0)
            {
                break;
            }

            read += batch.Length;
        }

        Assert.Equal(150, read);
        await Task.Delay(50);

        using var channel = new RedisUpdateChannel(
            redis.Connection,
            options,
            NullLogger<RedisUpdateChannel>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var received = new HashSet<int>();
        for (var index = 0; index < 150; index++)
        {
            var lease = await channel.DequeueAsync(cancellation.Token);
            Assert.NotNull(lease);
            received.Add(lease.Update.Id);
            await lease.CompleteAsync();
        }

        Assert.Equal(150, received.Count);
        Assert.All(Enumerable.Range(1, 150), id => Assert.Contains(id, received));
        Assert.Equal(0, (await database.StreamPendingAsync("updates", "workers")).PendingMessageCount);
    }

    [SkippableFact]
    public async Task ChannelDoesNotReclaimOwnPendingEntries()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var options = Options.Create(new CnetRedisOptions
        {
            StreamName = "updates",
            ConsumerGroup = "workers",
            PendingClaimIdle = TimeSpan.FromMilliseconds(10),
        });
        using var channel = new RedisUpdateChannel(
            redis.Connection,
            options,
            NullLogger<RedisUpdateChannel>.Instance);

        await channel.EnqueueAsync(Update(1), CancellationToken.None);
        using var firstCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var lease = await channel.DequeueAsync(firstCancellation.Token);
        Assert.NotNull(lease);

        await Task.Delay(40);

        using var waitCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var duplicate = await channel.DequeueAsync(waitCancellation.Token);

        Assert.Null(duplicate);
        await lease.CompleteAsync();
    }

    [SkippableFact]
    public async Task ChannelAcknowledgesMalformedPayloadsAndDeliversValidOnes()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var options = Options.Create(new CnetRedisOptions
        {
            StreamName = "updates",
            ConsumerGroup = "workers",
            PendingClaimIdle = TimeSpan.FromMilliseconds(10),
        });
        var database = redis.Database;
        await database.StreamCreateConsumerGroupAsync("updates", "workers", StreamPosition.Beginning, createStream: true);
        await database.StreamAddAsync("updates", [new NameValueEntry("u", "{not-json")]);
        await database.StreamAddAsync("updates", [new NameValueEntry("u", SerializeUpdate(7))]);
        await database.StreamAddAsync("updates", [new NameValueEntry("other", "value")]);

        using var channel = new RedisUpdateChannel(
            redis.Connection,
            options,
            NullLogger<RedisUpdateChannel>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var lease = await channel.DequeueAsync(cancellation.Token);

        Assert.NotNull(lease);
        Assert.Equal(7, lease.Update.Id);
        Assert.Equal(1, (await database.StreamPendingAsync("updates", "workers")).PendingMessageCount);

        await lease.CompleteAsync();
        Assert.Equal(0, (await database.StreamPendingAsync("updates", "workers")).PendingMessageCount);
    }

    [SkippableFact]
    public async Task AlbumStoreCollectsSortedAlbumsUsingClusterSafeKeys()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var store = new RedisAlbumStore(
            redis.Connection,
            Options.Create(new CnetRedisOptions { KeyPrefix = "cnet" }));
        var first = Message(2, chatId: 10, group: "g1");
        var second = Message(1, chatId: 10, group: "g1");

        await store.AddAsync(first, TimeSpan.Zero);
        await store.AddAsync(second, TimeSpan.Zero);

        var keys = redis.GetServer().Keys(pattern: "cnet:*").Select(key => key.ToString()).ToArray();
        Assert.Contains("cnet:{album}:due", keys);
        Assert.Contains("cnet:{album}:items:10:g1", keys);

        var due = await store.CollectDueAsync();

        var album = Assert.Single(due);
        Assert.Equal([1, 2], album.Select(message => message.Id).ToArray());
        Assert.Empty(await store.CollectDueAsync());
        Assert.Empty(redis.GetServer().Keys(pattern: "cnet:*"));
    }

    [SkippableFact]
    public async Task AlbumStoreSkipsMalformedPayloads()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var store = new RedisAlbumStore(
            redis.Connection,
            Options.Create(new CnetRedisOptions { KeyPrefix = "cnet" }));
        var database = redis.Database;
        var valid = Message(3, chatId: 20, group: "g2");
        await database.ListRightPushAsync("cnet:{album}:items:20:g2", "{not-json");
        await database.ListRightPushAsync("cnet:{album}:items:20:g2", JsonSerializer.Serialize(valid, JsonBotSerializerContext.Default.Message));
        await database.SortedSetAddAsync(
            "cnet:{album}:due",
            "20:g2",
            DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds());

        var due = await store.CollectDueAsync();

        var album = Assert.Single(due);
        var message = Assert.Single(album);
        Assert.Equal(3, message.Id);
    }

    [SkippableFact]
    public async Task OutboundThrottleEnforcesChatIntervalAndCancellation()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var redisOptions = Options.Create(new CnetRedisOptions { KeyPrefix = "cnet" });
        var throttle = new RedisOutboundThrottle(
            redis.Connection,
            redisOptions,
            Options.Create(new CnetOptions
            {
                EnableOutboundThrottle = true,
                OutboundPerChatIntervalMilliseconds = 60,
                OutboundGlobalPerSecond = 100,
            }));

        await throttle.WaitAsync(1);
        var started = Environment.TickCount64;
        await throttle.WaitAsync(1);
        var elapsed = Environment.TickCount64 - started;

        Assert.True(elapsed >= 40, $"expected the second send to wait, waited {elapsed}ms");

        // A long interval on a different chat, so the window cannot expire before cancellation
        // fires: otherwise the assertion races the 60 ms window above under load.
        var longInterval = new RedisOutboundThrottle(
            redis.Connection,
            redisOptions,
            Options.Create(new CnetOptions
            {
                EnableOutboundThrottle = true,
                OutboundPerChatIntervalMilliseconds = 5000,
                OutboundGlobalPerSecond = 100,
            }));

        await longInterval.WaitAsync(2);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => longInterval.WaitAsync(2, cancellation.Token));

        var keys = redis.GetServer().Keys(pattern: "cnet:*").Select(key => key.ToString()).ToArray();
        Assert.Contains("cnet:{throttle}:global", keys);
        Assert.Contains(keys, key => key.StartsWith("cnet:{throttle}:chat:", StringComparison.Ordinal));

        var disabled = new RedisOutboundThrottle(
            redis.Connection,
            redisOptions,
            Options.Create(new CnetOptions { EnableOutboundThrottle = false }));
        await redis.FlushAsync();
        await disabled.WaitAsync(1);
        Assert.Empty(redis.GetServer().Keys(pattern: "cnet:*"));
    }

    [SkippableFact]
    public async Task SessionStorageSerializesConcurrentUpdates()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var storage = new RedisSessionStorage(
            redis.Connection,
            Options.Create(new CnetRedisOptions { KeyPrefix = "cnet" }));

        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => storage.UpdateAsync(
            "counter",
            current => (int.Parse(current ?? "0", System.Globalization.CultureInfo.InvariantCulture) + 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture)))));

        Assert.Equal("32", await storage.GetAsync("counter"));
    }

    [SkippableFact]
    public async Task ReplayGuardAndRateLimiterShareRedisState()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var options = Options.Create(new CnetRedisOptions
        {
            KeyPrefix = "cnet",
            ReplayWindow = TimeSpan.FromMilliseconds(100),
        });
        var guard = new RedisReplayGuard(redis.Connection, options);
        Assert.True(await guard.TryRegisterAsync(1));
        Assert.False(await guard.TryRegisterAsync(1));

        var limiter = new RedisInboundRateLimiter(2, redis.Connection, options);
        Assert.True(await limiter.TryRegisterAsync(10));
        Assert.True(await limiter.TryRegisterAsync(10));
        Assert.False(await limiter.TryRegisterAsync(10));
        Assert.True(await limiter.TryRegisterAsync(11));
    }

    private static string SerializeUpdate(int id)
        => JsonSerializer.Serialize(Update(id), JsonBotSerializerContext.Default.Update);

    private static Update Update(int id)
        => new()
        {
            Id = id,
            Message = TestMessages.Text("hello", chatId: 1, messageId: id, userId: 1),
        };

    private static Message Message(int id, long chatId, string group)
        => new()
        {
            Id = id,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = chatId, Type = Telegram.Bot.Types.Enums.ChatType.Private },
            From = new User { Id = chatId, FirstName = "Test" },
            MediaGroupId = group,
        };

    [SkippableFact]
    public async Task EnqueueWritesTheVersionedEnvelopeAndReadsLegacyEntries()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var options = Options.Create(new CnetRedisOptions
        {
            StreamName = "updates",
            ConsumerGroup = "workers",
            StreamMaxLength = 1000,
        });
        var channel = new RedisUpdateChannel(redis.Connection, options, NullLogger<RedisUpdateChannel>.Instance);

        // one payload written by this build, one written by 1.8
        await channel.EnqueueAsync(SampleUpdate(2), CancellationToken.None);
        await redis.Database.StreamAddAsync("updates", [new NameValueEntry("u", SerializeUpdate(1))]);

        var entries = await redis.Database.StreamRangeAsync("updates");
        var written = entries.Single(entry => RedisPayloads.VersionOf(entry["u"].ToString()) == RedisPayloads.CurrentVersion);
        Assert.StartsWith("{\"v\":1,\"u\":", written["u"].ToString(), StringComparison.Ordinal);

        var seen = new List<int>();
        while (seen.Count < 2)
        {
            var lease = await channel.DequeueAsync(CancellationToken.None);
            Assert.NotNull(lease);
            seen.Add(lease.Update.Id);
            await lease.CompleteAsync();
        }

        Assert.Equal([1, 2], seen.Order());
        channel.Dispose();
    }

    private static Update SampleUpdate(int id) => new()
    {
        Id = id,
        Message = new Message
        {
            Id = id,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = 100, Type = Telegram.Bot.Types.Enums.ChatType.Private },
            Text = "u" + id,
        },
    };

    [SkippableFact]
    public async Task AlbumStoreReadsBothTheEnvelopeAndAPreVersionedItem()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var options = Options.Create(new CnetRedisOptions { KeyPrefix = "cnet:" });
        var store = new RedisAlbumStore(redis.Connection, options);
        var database = redis.Database;

        var versioned = SampleAlbumMessage(2, "g1");
        await store.AddAsync(versioned, TimeSpan.Zero);

        // a 1.8 payload, written the way the old store wrote it
        var legacy = SampleAlbumMessage(1, "g1");
        var legacyJson = JsonSerializer.Serialize(legacy, JsonBotSerializerContext.Default.Message);
        await database.ListRightPushAsync("cnet::{album}:items:100:g1", legacyJson);
        await database.SortedSetAddAsync("cnet::{album}:due", "100:g1", DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());

        var albums = await store.CollectDueAsync();

        var collected = Assert.Single(albums);
        Assert.Equal([1, 2], collected.Select(message => message.Id));
    }

    private static Message SampleAlbumMessage(int id, string group) => new()
    {
        Id = id,
        Date = DateTime.UtcNow,
        Chat = new Chat { Id = 100, Type = Telegram.Bot.Types.Enums.ChatType.Private },
        MediaGroupId = group,
        Photo = [new PhotoSize { FileId = "f" + id, FileUniqueId = "u" + id, Width = 10, Height = 10 }],
    };
}
