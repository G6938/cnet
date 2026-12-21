using Cnet.DependencyInjection;
using Cnet.TelegramBot;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Telegram.Bot;

namespace Cnet.Tests;

/// <summary>
/// One switch decides which client the runtime talks to. Telegram.Bot stays the default, so nothing
/// changes for an existing bot; the engine is one builder call away, and asking for it without the
/// package fails at startup with a message that says what to do.
/// </summary>
public sealed class TransportSelectionTests
{
    private const string Token = "123456:test-token";

    [Fact]
    public void TelegramBotIsTheDefault()
    {
        using var provider = Build(builder => { });

        Assert.Equal(CnetTransport.TelegramBot, provider.GetRequiredService<IOptions<CnetOptions>>().Value.Transport);
        Assert.IsType<TelegramBotClient>(provider.GetRequiredService<ITelegramBotClient>());
    }

    [Fact]
    public void UseCnetTransportSwitchesTheClient()
    {
        using var provider = Build(builder => builder.UseCnetTransport());

        Assert.Equal(CnetTransport.CnetEngine, provider.GetRequiredService<IOptions<CnetOptions>>().Value.Transport);
        Assert.IsType<TelegramBotAdapter>(provider.GetRequiredService<ITelegramBotClient>());
    }

    [Fact]
    public void AskingForTheEngineWithoutThePackageFailsWithAnInstruction()
    {
        using var provider = Build(builder => { }, options => options.Transport = CnetTransport.CnetEngine);

        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ITelegramBotClient>());

        Assert.Contains("UseCnetTransport", error.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Build(
        Action<CnetBuilder> configure,
        Action<CnetOptions>? options = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var builder = services.AddCnet(configuration =>
        {
            configuration.BotToken = Token;
            options?.Invoke(configuration);
        });
        configure(builder);
        return services.BuildServiceProvider();
    }
}
