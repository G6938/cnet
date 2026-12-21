using Cnet.Albums;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Cnet.Tests;

public sealed class AlbumTests
{
    [Fact]
    public async Task AggregatesByChatAndMediaGroup()
    {
        var store = new InMemoryAlbumStore();
        var delay = TimeSpan.FromMilliseconds(20);

        await store.AddAsync(Message(1, chatId: 10, group: "g1"), delay);
        await store.AddAsync(Message(2, chatId: 10, group: "g1"), delay);
        await store.AddAsync(Message(3, chatId: 11, group: "g1"), delay);
        await store.AddAsync(Message(4, chatId: 10, group: "g2"), delay);

        Assert.Empty(await store.CollectDueAsync());

        await Task.Delay(40);

        var due = await store.CollectDueAsync();
        Assert.Equal(3, due.Count);
        Assert.Contains(due, album => album.Count == 2 && album[0].Chat.Id == 10 && album[0].MediaGroupId == "g1");
        Assert.Contains(due, album => album.Count == 1 && album[0].Chat.Id == 11);
        Assert.Contains(due, album => album.Count == 1 && album[0].MediaGroupId == "g2");

        Assert.Empty(await store.CollectDueAsync());
    }

    [Fact]
    public async Task MediaGroupMiddlewareSwallowsAlbumUpdates()
    {
        var handled = 0;
        var router = new CnetRouter();
        router.AddMessageHandler(_ =>
        {
            handled++;
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options =>
            {
                options.BotToken = "123456:test-token";
                options.AlbumFlushDelayMilliseconds = 10;
            });
            services.AddSingleton(router);
            services.AddScoped<IUpdateMiddleware, MediaGroupMiddleware>();
            services.AddSingleton<IAlbumStore, InMemoryAlbumStore>();
        });

        await harness.DispatchAsync(new Telegram.Bot.Types.Update
        {
            Id = 1,
            Message = Message(1, chatId: 10, group: "g1"),
        });

        Assert.Equal(0, handled);
    }

    private static Telegram.Bot.Types.Message Message(int id, long chatId, string group)
        => new()
        {
            Id = id,
            Date = DateTime.UtcNow,
            Chat = new Telegram.Bot.Types.Chat { Id = chatId, Type = Telegram.Bot.Types.Enums.ChatType.Private },
            From = new Telegram.Bot.Types.User { Id = chatId, FirstName = "Test" },
            MediaGroupId = group,
        };
}
