using Cnet.DependencyInjection;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

public sealed class RouterConcurrencyTests
{
    [Fact]
    public async Task ConcurrentRegistrationsAndRoutesAreThreadSafe()
    {
        var router = new CnetRouter();
        var commandHits = 0;
        var callbackHits = 0;
        router.AddCommand("start", _ =>
        {
            Interlocked.Increment(ref commandHits);
            return Task.CompletedTask;
        });
        router.AddCallback("menu", _ =>
        {
            Interlocked.Increment(ref callbackHits);
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token"));
        var client = harness.Services.GetRequiredService<CnetClient>();

        var writers = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var index = 0; index < 50; index++)
            {
                router.AddCommand("cmd" + worker + "_" + index, static _ => Task.CompletedTask);
                router.AddCallback("cb" + worker + ":" + index, static _ => Task.CompletedTask);
                router.AddMessageHandler(static _ => Task.CompletedTask);
                router.AddStateHandler("state" + worker + "_" + index, static _ => Task.CompletedTask);
                router.AddAlbumHandler(static _ => Task.CompletedTask);
                router.AddUpdateHandler(UpdateType.Message, static _ => Task.CompletedTask);
            }
        })).ToArray();

        var readers = Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            for (var index = 0; index < 100; index++)
            {
                await router.RouteAsync(new UpdateContext(new Update
                {
                    Id = worker * 1000 + index + 1,
                    Message = TestMessages.Text("/start", chatId: 1, messageId: index + 1, userId: 1),
                }, client, harness.Services, CancellationToken.None));

                await router.RouteAsync(new UpdateContext(new Update
                {
                    Id = 100_000 + worker * 1000 + index,
                    CallbackQuery = new CallbackQuery
                    {
                        Id = "q",
                        From = new User { Id = 1, FirstName = "Test" },
                        Data = "menu:home",
                        ChatInstance = "ci",
                        Message = TestMessages.Text("x", chatId: 1, messageId: 1, userId: 1),
                    },
                }, client, harness.Services, CancellationToken.None));
            }
        })).ToArray();

        await Task.WhenAll(writers.Concat(readers));

        Assert.Equal(800, commandHits);
        Assert.Equal(800, callbackHits);

        var finalCommandHit = false;
        router.AddCommand("final", _ =>
        {
            finalCommandHit = true;
            return Task.CompletedTask;
        });
        await router.RouteAsync(new UpdateContext(new Update
        {
            Id = 900_001,
            Message = TestMessages.Text("/final", chatId: 1, messageId: 1, userId: 1),
        }, client, harness.Services, CancellationToken.None));
        Assert.True(finalCommandHit);

        var finalCallbackHit = false;
        router.AddCallback("final:", _ =>
        {
            finalCallbackHit = true;
            return Task.CompletedTask;
        });
        await router.RouteAsync(new UpdateContext(new Update
        {
            Id = 900_002,
            CallbackQuery = new CallbackQuery
            {
                Id = "q2",
                From = new User { Id = 1, FirstName = "Test" },
                Data = "final:item",
                ChatInstance = "ci",
                Message = TestMessages.Text("x", chatId: 1, messageId: 1, userId: 1),
            },
        }, client, harness.Services, CancellationToken.None));
        Assert.True(finalCallbackHit);
    }

    [Fact]
    public async Task DuplicateCallbackPrefixUsesLatestRegistration()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddCallback("menu", _ =>
        {
            calls.Add("first");
            return Task.CompletedTask;
        });
        router.AddCallback("menu", _ =>
        {
            calls.Add("second");
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
        });

        await harness.SendCallbackAsync("menu:item");

        Assert.Equal(["second"], calls);
    }

    [Fact]
    public async Task CallbackWithoutDataMatchesEmptyPrefix()
    {
        var payloads = new List<string>();
        var router = new CnetRouter();
        router.AddCallback(string.Empty, context =>
        {
            payloads.Add(context.Payload);
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
        });
        var client = harness.Services.GetRequiredService<CnetClient>();

        await router.RouteAsync(new UpdateContext(new Update
        {
            Id = 1,
            CallbackQuery = new CallbackQuery
            {
                Id = "q",
                From = new User { Id = 1, FirstName = "Test" },
                Data = null,
                ChatInstance = "ci",
                Message = TestMessages.Text("x", chatId: 1, messageId: 1, userId: 1),
            },
        }, client, harness.Services, CancellationToken.None));

        Assert.Equal([string.Empty], payloads);
    }

    [Fact]
    public async Task UnmatchedCommandFallsThroughToUpdateHandlers()
    {
        var called = false;
        var router = new CnetRouter();
        router.AddUpdateHandler(UpdateType.Message, _ =>
        {
            called = true;
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
        });

        await harness.SendTextAsync("/unknown");

        Assert.True(called);
    }
}
