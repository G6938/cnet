using Cnet.BotApi;
using Cnet.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Telegram.Bot;

namespace Cnet.TelegramBot;

public static class CnetTransportExtensions
{
    /// <summary>
    /// Runs the whole runtime on the cnet engine instead of Telegram.Bot. Everything above the
    /// transport — routing, pipeline, sessions, throttle — stays identical, which is exactly what
    /// makes the runtime's own test suite a judgement on the engine.
    /// </summary>
    public static CnetBuilder UseCnetTransport(this CnetBuilder builder, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddOptions<CnetOptions>().Configure(options => options.Transport = CnetTransport.CnetEngine);
        builder.Services.RemoveAll<ICnetEngineClientFactory>();
        builder.Services.AddSingleton<ICnetEngineClientFactory>(provider => new EngineClientFactory(httpClient, provider, AdapterModelFidelity.Full));

        return builder;
    }

    /// <summary>
    /// Same switch, with a say over how much of a message reaches the handler.
    /// <see cref="AdapterModelFidelity.Fast"/> copies the fields the runtime routes on;
    /// <see cref="AdapterModelFidelity.Full"/> re-reads the whole payload so <c>photo</c>,
    /// <c>entities</c> and replies survive, at the cost of a JSON round trip per message.
    /// </summary>
    public static CnetBuilder UseCnetTransport(
        this CnetBuilder builder,
        AdapterModelFidelity fidelity,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddOptions<CnetOptions>().Configure(options => options.Transport = CnetTransport.CnetEngine);
        builder.Services.RemoveAll<ICnetEngineClientFactory>();
        builder.Services.AddSingleton<ICnetEngineClientFactory>(provider => new EngineClientFactory(httpClient, provider, fidelity));

        return builder;
    }

    private sealed class EngineClientFactory(HttpClient? httpClient, IServiceProvider services, AdapterModelFidelity fidelity) : ICnetEngineClientFactory
    {
        private IServiceProvider ServiceProvider { get; } = services;

        public ITelegramBotClient Create(HttpClient pooled, CnetOptions options)
        {
            var logger = ServiceProvider.GetService<ILogger<TelegramBotAdapter>>();
            var sink = ServiceProvider.GetService<IUnmappedUpdateSink>();
            var http = httpClient ?? pooled;
            var baseUri = string.IsNullOrWhiteSpace(options.ApiBaseUrl) ? null : new Uri(options.ApiBaseUrl);
            return new TelegramBotAdapter(new BotClient(options.BotToken, http, baseUri), logger, sink)
            {
                // A running bot keeps polling when it meets an update kind this adapter cannot map;
                // the kind is logged instead of the whole batch failing.
                UnmappedUpdates = UnmappedUpdateKind.Skip,
                ModelFidelity = fidelity,
            };
        }
    }
}
