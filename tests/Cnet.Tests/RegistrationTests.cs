using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Cnet.Tests;

public sealed class RegistrationTests
{
    [Fact]
    public void AddCnetRegistersCoreServicesAndHandlers()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services
            .AddCnet(options => options.BotToken = "123456:test-token")
            .OnCommand("start", _ => Task.CompletedTask)
            .OnCallback("menu", _ => Task.CompletedTask);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        Assert.NotNull(provider.GetRequiredService<CnetClient>());
        Assert.NotNull(provider.GetRequiredService<IUpdateChannel>());
        Assert.NotNull(provider.GetRequiredService<CnetRouter>());
        Assert.Contains(provider.GetServices<IHostedService>(), service => service is UpdateProcessorService);
    }

    [Fact]
    public void BuilderRegistersScopedHandlerTypes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services
            .AddCnet(options => options.BotToken = "123456:test-token")
            .OnCommand<StartHandler>()
            .UseReplayGuard();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<UpdatePipeline>());
        Assert.NotNull(provider.GetRequiredService<IReplayGuard>());
    }

    [Fact]
    public void OptionsValidationFailsWithoutToken()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCnet(options => options.BotToken = "");

        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<CnetOptions>>().Value);
    }

    [Fact]
    public async Task HarnessDrivesACommandThroughTheWholePipeline()
    {
        await using var harness = new BotTestHarness(services => services
            .AddCnet(options => options.BotToken = "123456:test-token")
            .OnCommand("start", context => context.ReplyAsync("hello from /start")));

        await harness.SendCommandAsync("start");

        var sent = Assert.Single(harness.Bot.SentMessages);
        Assert.Equal("hello from /start", sent.Text);
        Assert.Equal(100, sent.ChatId);
    }

    private sealed class StartHandler : ICommandHandler
    {
        public static string Command => "start";

        public Task HandleAsync(CommandContext context) => context.ReplyAsync("hello");
    }
}
