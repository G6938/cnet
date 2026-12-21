using Cnet.Albums;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot.Types;

namespace Cnet.Tests;

public sealed class AlbumConcurrencyTests
{
    [Fact]
    public async Task ConcurrentAddAndCollectNeverLosesOrDuplicatesMessages()
    {
        var store = new InMemoryAlbumStore();
        var added = new List<int>();
        var addedLock = new Lock();
        var collected = new System.Collections.Concurrent.ConcurrentBag<int>();
        using var stop = new CancellationTokenSource();

        var collector = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var due = await store.CollectDueAsync();
                foreach (var album in due)
                {
                    foreach (var message in album)
                    {
                        collected.Add(message.Id);
                    }
                }

                await Task.Yield();
            }
        });

        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            for (var index = 0; index < 100; index++)
            {
                var id = worker * 1000 + index + 1;
                await store.AddAsync(Message(id, chatId: 1, group: "g"), TimeSpan.Zero);
                lock (addedLock)
                {
                    added.Add(id);
                }
            }
        })));

        await stop.CancelAsync();
        await collector;

        foreach (var album in await store.CollectDueAsync())
        {
            foreach (var message in album)
            {
                collected.Add(message.Id);
            }
        }

        Assert.Equal(added.Count, collected.Count);
        Assert.Equal(added.OrderBy(id => id), collected.OrderBy(id => id));
    }

    [Fact]
    public async Task CollectDueSortsMessagesByMessageId()
    {
        var store = new InMemoryAlbumStore();

        await store.AddAsync(Message(3, chatId: 1, group: "g"), TimeSpan.Zero);
        await store.AddAsync(Message(1, chatId: 1, group: "g"), TimeSpan.Zero);
        await store.AddAsync(Message(2, chatId: 1, group: "g"), TimeSpan.Zero);

        var album = Assert.Single(await store.CollectDueAsync());
        Assert.Equal([1, 2, 3], album.Select(message => message.Id).ToArray());
    }

    [Fact]
    public async Task AlbumFlushServiceIsolatesHandlerFailures()
    {
        var handled = new TaskCompletionSource<IReadOnlyList<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<IReadOnlyList<Message>> albums =
        [
            [Message(1, chatId: 1, group: "a"), Message(2, chatId: 1, group: "a")],
            [Message(3, chatId: 2, group: "b")],
        ];
        var store = new FixedAlbumStore(albums);
        var router = new CnetRouter();
        router.AddAlbumHandler(album =>
        {
            if (album.ChatId == 1)
            {
                throw new InvalidOperationException("boom");
            }

            handled.TrySetResult([.. album.MessageIds]);
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
            services.AddSingleton<IAlbumStore>(store);
        });

        var service = new AlbumFlushService(
            store,
            harness.Services.GetRequiredService<IServiceScopeFactory>(),
            router,
            NullLogger<AlbumFlushService>.Instance);

        await service.StartAsync(CancellationToken.None);
        try
        {
            var ids = await handled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal([3], ids);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task MediaGroupMiddlewareStoresPartsWithConfiguredDelay()
    {
        var store = new RecordingAlbumStore();
        var router = new CnetRouter();
        var passed = 0;
        router.AddMessageHandler(_ =>
        {
            Interlocked.Increment(ref passed);
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options =>
            {
                options.BotToken = "123456:test-token";
                options.AlbumFlushDelayMilliseconds = 123;
            });
            services.AddSingleton(router);
            services.AddSingleton<IAlbumStore>(store);
            services.AddScoped<IUpdateMiddleware, MediaGroupMiddleware>();
        });

        await harness.DispatchAsync(new Update
        {
            Id = 1,
            Message = Message(1, chatId: 10, group: "g"),
        });

        var call = Assert.Single(store.Calls);
        Assert.Equal(TimeSpan.FromMilliseconds(123), call.Delay);
        Assert.Equal(0, passed);

        await harness.SendTextAsync("plain", chatId: 10, userId: 10);
        Assert.Equal(1, passed);
    }

    private static Message Message(int id, long chatId, string group)
        => new()
        {
            Id = id,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = chatId, Type = Telegram.Bot.Types.Enums.ChatType.Private },
            From = new User { Id = chatId, FirstName = "Test" },
            MediaGroupId = group,
        };

    private sealed class FixedAlbumStore(IReadOnlyList<IReadOnlyList<Message>> albums) : IAlbumStore
    {
        private int _claimed;

        public ValueTask AddAsync(Message message, TimeSpan flushDelay, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;

        public ValueTask<IReadOnlyList<IReadOnlyList<Message>>> CollectDueAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<IReadOnlyList<Message>> claimed = Interlocked.Exchange(ref _claimed, 1) == 0 ? albums : [];
            return ValueTask.FromResult(claimed);
        }
    }

    private sealed class RecordingAlbumStore : IAlbumStore
    {
        public List<(Message Message, TimeSpan Delay)> Calls { get; } = [];

        public ValueTask AddAsync(Message message, TimeSpan flushDelay, CancellationToken cancellationToken = default)
        {
            Calls.Add((message, flushDelay));
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<IReadOnlyList<Message>>> CollectDueAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<IReadOnlyList<Message>>>([]);
    }
}
