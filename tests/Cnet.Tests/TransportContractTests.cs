using System.Net;
using System.Text;
using System.Text.Json;
using Cnet.BotApi;
using Cnet.Contracts;
using Cnet.DependencyInjection;
using Cnet.TelegramBot;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot;

namespace Cnet.Tests;

/// <summary>
/// The transport contract is the seam between a bot and whatever carries its bytes: the engine
/// implements it directly, the adapter delegates to the engine, and a bot can resolve it when it
/// needs the raw wire without going through the typed helpers.
/// </summary>
public sealed class TransportContractTests
{
    private const string Token = "123456:test-token";

    [Fact]
    public void TheEngineAndTheAdapterBothCarryTheContract()
    {
        var engine = new BotClient(Token, new HttpClient(new Stub((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)))));

        Assert.IsAssignableFrom<IBotTransport>(engine);
        Assert.True(engine.SupportsLocalServer);

        var adapter = new TelegramBotAdapter(engine);

        Assert.IsAssignableFrom<IBotTransport>(adapter);
        Assert.True(((IBotTransport)adapter).SupportsLocalServer);
    }

    [Fact]
    public async Task ARawSendThroughTheContractReachesTheSameMethod()
    {
        string? path = null;
        string? body = null;
        var engine = new BotClient(Token, new HttpClient(new Stub(async (request, token) =>
        {
            path = request.RequestUri!.AbsolutePath;
            body = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true,\"result\":{\"id\":42,\"is_bot\":true,\"first_name\":\"cnet\"}}", Encoding.UTF8, "application/json"),
            };
        })));

        var me = await ((IBotTransport)engine).SendRawAsync("getMe");

        Assert.Equal($"/bot{Token}/getMe", path);
        Assert.Equal(42, me.GetProperty("id").GetInt64());
        Assert.Equal("{}", body);
    }

    [Fact]
    public async Task TheAdapterForwardsDownloadThroughTheContract()
    {
        var engine = new BotClient(Token, new HttpClient(new Stub((request, _) =>
        {
            Assert.Contains("/file/bot", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent("payload"u8.ToArray()),
            });
        })));

        using var destination = new MemoryStream();
        await ((IBotTransport)new TelegramBotAdapter(engine)).DownloadFileAsync("images/file.jpg", destination);

        Assert.Equal("payload", Encoding.UTF8.GetString(destination.ToArray()));
    }

    [Fact]
    public void TheRuntimeResolvesTheContractOnlyOnATransportThatOffersIt()
    {
        using var engine = Build(builder => builder.UseCnetTransport());
        using var telegram = Build(builder => { });

        Assert.IsAssignableFrom<IBotTransport>(engine.GetRequiredService<IBotTransport>());

        var error = Assert.Throws<InvalidOperationException>(() => telegram.GetRequiredService<IBotTransport>());
        Assert.Contains("IBotTransport", error.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Build(Action<CnetBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var builder = services.AddCnet(options => options.BotToken = Token);
        configure(builder);
        return services.BuildServiceProvider();
    }

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }
}
