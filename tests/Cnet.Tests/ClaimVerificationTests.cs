using Cnet;
using Cnet.Redis;
using Cnet.Sessions;
using Cnet.Testing;
using Cnet.Throttling;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;

namespace Cnet.Tests;

/// <summary>
/// Verifies the behaviours that the release notes state as caveats, so the statements stay true
/// rather than becoming folklore.
/// </summary>
public sealed class ClaimVerificationTests
{
    [Fact]
    public async Task CanceledCallerFailsFastWithoutStartingARequest()
    {
        var bot = new FakeBotClient
        {
            Responder = request => request is GetMeRequest
                ? new BotFullInfo { Id = 1, FirstName = "Bot", Username = "test_bot" }
                : null,
        };
        var client = CreateClient(bot);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetMeAsync(cancellation.Token));

        Assert.Empty(bot.Requests.OfType<GetMeRequest>());

        var me = await client.GetMeAsync();

        Assert.Equal("test_bot", me.Username);
        Assert.Single(bot.Requests.OfType<GetMeRequest>());
    }

    [Fact]
    public async Task CancelingOneCallerDoesNotCancelTheSharedGetMeRequest()
    {
        var bot = new GatedBotClient();
        var client = CreateClient(bot);
        using var cancellation = new CancellationTokenSource();

        var canceledCaller = client.GetMeAsync(cancellation.Token);

        var started = Environment.TickCount64;
        while (bot.GetMeCalls == 0 && Environment.TickCount64 - started < 5000)
        {
            await Task.Delay(5);
        }

        Assert.Equal(1, bot.GetMeCalls);

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledCaller);

        bot.Complete(new BotFullInfo { Id = 1, FirstName = "Bot", Username = "test_bot" });

        var me = await client.GetMeAsync();

        Assert.Equal("test_bot", me.Username);
        Assert.Equal(1, bot.GetMeCalls);
    }

    [Fact]
    public async Task StorageWithoutAnAtomicUpdateKeepsTheReadModifyWriteShape()
    {
        var storage = new RecordingStorage("{\"State\":\"before\",\"Data\":{}}");
        var session = new Session(storage, "key", CancellationToken.None);

        await session.SetStateAsync("after").WaitAsync(TimeSpan.FromSeconds(10));

        // The default UpdateAsync does get-then-set with no compare-and-set: whatever landed
        // between the read and the write is overwritten unnoticed.
        Assert.Equal(["get", "set"], storage.Operations);
        Assert.Equal("{\"State\":\"after\",\"Data\":{}}", storage.Value);
        Assert.Equal("{\"State\":\"concurrent-writer\",\"Data\":{}}", storage.InterveningValue);
    }

    [Fact]
    public async Task BuiltInStorageIsAtomicForTheSameScenario()
    {
        var storage = new InMemorySessionStorage();
        var first = new Session(storage, "key", CancellationToken.None);
        var second = new Session(storage, "key", CancellationToken.None);

        await Task.WhenAll(
            first.SetAsync("a", 1),
            second.SetAsync("b", 2));

        var reader = new Session(storage, "key", CancellationToken.None);

        Assert.Equal(1, await reader.GetAsync<int>("a"));
        Assert.Equal(2, await reader.GetAsync<int>("b"));
    }

    private static CnetClient CreateClient(ITelegramBotClient bot)
        => new(
            bot,
            new NoopThrottle(),
            Options.Create(new CnetOptions { EnableOutboundThrottle = false, MaxSendAttempts = 1 }));

    private sealed class NoopThrottle : IOutboundThrottle
    {
        public Task WaitAsync(long chatId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>A storage that implements only the three original members, so it inherits the default
    /// (read-modify-write) <see cref="ISessionStorage.UpdateAsync"/>.</summary>
    private sealed class RecordingStorage(string initial) : ISessionStorage
    {
        public List<string> Operations { get; } = [];

        public string InterveningValue { get; } = "{\"State\":\"concurrent-writer\",\"Data\":{}}";

        public string? Value { get; private set; } = initial;

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            Operations.Add("get");
            var read = Value;
            Value = InterveningValue;
            return Task.FromResult(read);
        }

        public Task SetAsync(string key, string value, TimeSpan? lifetime = null, CancellationToken cancellationToken = default)
        {
            Operations.Add("set");
            Value = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            Operations.Add("remove");
            Value = null;
            return Task.CompletedTask;
        }
    }

    private sealed class GatedBotClient : ITelegramBotClient
    {
        private readonly TaskCompletionSource<BotFullInfo> _me =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int GetMeCalls { get; private set; }

        public bool LocalBotServer => false;

        public long BotId => 1;

        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

        public IExceptionParser ExceptionsParser { get; set; } = new DefaultExceptionParser();

        public event AsyncEventHandler<ApiRequestEventArgs>? OnMakingApiRequest;

        public event AsyncEventHandler<ApiResponseEventArgs>? OnApiResponseReceived;

        public void Complete(BotFullInfo info) => _me.TrySetResult(info);

        public Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            _ = OnMakingApiRequest;
            _ = OnApiResponseReceived;

            if (request is not GetMeRequest)
            {
                throw new InvalidOperationException("Unexpected request " + request.GetType().Name);
            }

            GetMeCalls++;
            return Unwrap<TResponse>(_me.Task);
        }

        public Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);

        private static async Task<T> Unwrap<T>(Task<BotFullInfo> source)
        {
            var info = await source.ConfigureAwait(false);
            return (T)(object)info;
        }
    }
}

public sealed class RedisKeyMigrationTests(RedisFixture redis) : IClassFixture<RedisFixture>
{
    [SkippableFact]
    public async Task ThrottleKeysCarryATtlSoOldWindowsExpire()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var throttle = CreateThrottle(perChatInterval: 500, globalPerSecond: 100);
        await throttle.WaitAsync(7);

        var database = redis.Database;
        var chatTtl = await database.KeyTimeToLiveAsync("cnet:{throttle}:chat:7");
        var globalTtl = await database.KeyTimeToLiveAsync("cnet:{throttle}:global");

        Assert.NotNull(chatTtl);
        Assert.NotNull(globalTtl);
        Assert.True(chatTtl > TimeSpan.Zero);
        Assert.True(globalTtl > TimeSpan.Zero);
    }

    [SkippableFact]
    public async Task KeysWrittenBy17AreIgnoredByTheCurrentImplementation()
    {
        Skip.If(!redis.Available, redis.SkipReason);
        await redis.FlushAsync();

        var database = redis.Database;
        await database.StringSetAsync("cnet:throttle:global:12345", "999");
        await database.ListRightPushAsync("cnet:album:items:10:g1", "{}");
        await database.SortedSetAddAsync("cnet:album:due", "10:g1", 0);

        var throttle = CreateThrottle(perChatInterval: 0, globalPerSecond: 100);
        await throttle.WaitAsync(1).WaitAsync(TimeSpan.FromSeconds(10));

        var albums = new RedisAlbumStore(redis.Connection, Options.Create(new CnetRedisOptions()));
        var due = await albums.CollectDueAsync();

        Assert.Empty(due);

        // The old aggregate index is the one key 1.7 wrote without any expiry, so it will not
        // disappear on its own after an upgrade; it simply stops being read.
        Assert.Null(await database.KeyTimeToLiveAsync("cnet:album:due"));
    }

    private RedisOutboundThrottle CreateThrottle(int perChatInterval, int globalPerSecond)
        => new(
            redis.Connection,
            Options.Create(new CnetRedisOptions()),
            Options.Create(new CnetOptions
            {
                EnableOutboundThrottle = true,
                OutboundPerChatIntervalMilliseconds = perChatInterval,
                OutboundGlobalPerSecond = globalPerSecond,
            }));
}
