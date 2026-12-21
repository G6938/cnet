using Cnet.DependencyInjection;
using Cnet.Routing;
using Cnet.Testing;
using Cnet.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Cnet.Tests;

public sealed class TextCatalogTests
{
    [Fact]
    public void FallsBackToFallbackLocaleThenKey()
    {
        var catalog = new TextCatalog { FallbackLocale = "en" };
        catalog.Add("en", "welcome", "Welcome, {0}!");
        catalog.Add("fa", "bye", "خداحافظ");

        Assert.Equal("Welcome, Ada!", catalog.Get("fa", "welcome", "Ada"));
        Assert.Equal("خداحافظ", catalog.Get("FA", "bye"));
        Assert.Equal("missing", catalog.Get("fa", "missing"));
    }

    [Fact]
    public void FormatsPlaceholdersInSinglePass()
    {
        var catalog = new TextCatalog();
        catalog.Add("en", "order", "{1} before {0}");
        catalog.Add("en", "literal", "{0} {x} {00} {1}");

        Assert.Equal("b before a", catalog.Get("en", "order", "a", "b"));
        Assert.Equal("value {x} {00} {1}", catalog.Get("en", "literal", "value"));
        Assert.Equal(":", catalog.Get("en", "{0}:", new object?[] { null }));
        Assert.Equal("{1}", catalog.Get("en", "{0}", "{1}", "expanded"));
    }

    [Fact]
    public async Task ConcurrentAddAndGetAreThreadSafe()
    {
        var catalog = new TextCatalog();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var index = 0; index < 200; index++)
            {
                var key = "k" + worker + "_" + index;
                catalog.Add("en", key, "v" + index);
                Assert.Equal("v" + index, catalog.Get("en", key));
            }
        })));
    }

    [Fact]
    public async Task ContextTFormatsTextForUserLanguage()
    {
        var router = new CnetRouter();
        router.AddCommand("start", context => context.ReplyAsync(context.T("welcome", context.From.FirstName)));

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token")
                .AddTexts(texts =>
                {
                    texts.Add("en", "welcome", "Hello, {0}!");
                    texts.Add("fa", "welcome", "سلام، {0}!");
                });
            services.AddSingleton(router);
        });

        await harness.SendCommandAsync("start");

        Assert.Equal("Hello, Test!", Assert.Single(harness.Bot.SentMessages).Text);
    }
}
