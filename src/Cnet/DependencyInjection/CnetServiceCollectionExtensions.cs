using Cnet.Albums;
using Cnet.Contracts;
using Cnet.Pipeline;
using Cnet.Polling;
using Cnet.Routing;
using Cnet.Sessions;
using Cnet.Text;
using Cnet.Throttling;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Cnet.DependencyInjection;

public static class CnetServiceCollectionExtensions
{
    public static CnetBuilder AddCnet(this IServiceCollection services, Action<CnetOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<CnetOptions>()
            .Configure(configure)
            .Validate(options => !string.IsNullOrWhiteSpace(options.BotToken), "CnetOptions.BotToken is required.")
            .Validate(options => options.UpdateQueueCapacity > 0, "CnetOptions.UpdateQueueCapacity must be positive.")
            .Validate(options => options.WorkerConcurrency > 0, "CnetOptions.WorkerConcurrency must be positive.")
            .Validate(options => options.MaxSendAttempts >= 1, "CnetOptions.MaxSendAttempts must be at least 1.")
            .Validate(options => options.PollingTimeoutSeconds >= 0, "CnetOptions.PollingTimeoutSeconds must not be negative.")
            .Validate(options => !options.EnableOutboundThrottle || options.OutboundGlobalPerSecond >= 1, "CnetOptions.OutboundGlobalPerSecond must be at least 1.")
            .Validate(options => options.OutboundPerChatIntervalMilliseconds >= 0, "CnetOptions.OutboundPerChatIntervalMilliseconds must not be negative.")
            .Validate(options => options.AlbumFlushDelayMilliseconds >= 0, "CnetOptions.AlbumFlushDelayMilliseconds must not be negative.")
            .Validate(
                options => string.IsNullOrWhiteSpace(options.ApiBaseUrl) || Uri.TryCreate(options.ApiBaseUrl, UriKind.Absolute, out _),
                "CnetOptions.ApiBaseUrl must be an absolute URI.")
            .ValidateOnStart();

        services
            .AddHttpClient("cnet-telegram")
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            })
            .AddTypedClient<ITelegramBotClient>((httpClient, provider) =>
            {
                var options = provider.GetRequiredService<IOptions<CnetOptions>>().Value;
                if (options.Transport == CnetTransport.CnetEngine)
                {
                    var engine = provider.GetService<ICnetEngineClientFactory>()
                        ?? throw new InvalidOperationException(
                            "CnetOptions.Transport is CnetTransport.CnetEngine, but no engine transport is registered. " +
                            "Reference the cnet.telegrambot package and call UseCnetTransport().");
                    return engine.Create(httpClient, options);
                }

                return new TelegramBotClient(TelegramClientOptionsFactory.Create(options), httpClient);
            });

        services.TryAddSingleton<CnetClient>();

        // The transport contract is optional: it exists for callers that want the raw wire (a proxy, a
        // recorder, tooling) without going through the send helpers. Not every transport offers it.
        services.TryAddSingleton<IBotTransport>(provider =>
            provider.GetRequiredService<ITelegramBotClient>() as IBotTransport
            ?? throw new InvalidOperationException(
                "The selected transport does not implement IBotTransport. It is offered by the cnet engine; " +
                "with Telegram.Bot, use ITelegramBotClient directly."));
        services.TryAddSingleton<CnetRouter>();
        services.TryAddSingleton<IOutboundThrottle, OutboundThrottle>();
        services.TryAddSingleton<ISessionStorage, InMemorySessionStorage>();
        services.TryAddSingleton<IUpdateChannel, BoundedUpdateChannel>();
        services.TryAddTransient<UpdatePipeline>(UpdatePipeline.Resolve);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, UpdateProcessorService>());

        return new CnetBuilder(services);
    }
}

public sealed class CnetBuilder(IServiceCollection services)
{
    public IServiceCollection Services { get; } = services;

    public CnetBuilder OnCommand(string command, Func<CommandContext, Task> handler)
    {
        Services.AddOptions<RouterRegistrations>().Configure(registrations =>
            registrations.Actions.Add(router => router.AddCommand(command, handler)));
        EnsureRouterConfigured();
        return this;
    }

    public CnetBuilder OnCallback(string prefix, Func<CallbackContext, Task> handler)
    {
        Services.AddOptions<RouterRegistrations>().Configure(registrations =>
            registrations.Actions.Add(router => router.AddCallback(prefix, handler)));
        EnsureRouterConfigured();
        return this;
    }

    public CnetBuilder OnMessage(Func<MessageContext, Task> handler)
    {
        Services.AddOptions<RouterRegistrations>().Configure(registrations =>
            registrations.Actions.Add(router => router.AddMessageHandler(handler)));
        EnsureRouterConfigured();
        return this;
    }

    public CnetBuilder OnUpdate(UpdateType type, Func<UpdateContext, Task> handler)
    {
        Services.AddOptions<RouterRegistrations>().Configure(registrations =>
            registrations.Actions.Add(router => router.AddUpdateHandler(type, handler)));
        EnsureRouterConfigured();
        return this;
    }

    public CnetBuilder OnCommand<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>()
        where THandler : class, ICommandHandler
    {
        Services.TryAddScoped<THandler>();
        return OnCommand(THandler.Command, context =>
            context.Services.GetRequiredService<THandler>().HandleAsync(context));
    }

    public CnetBuilder OnCallback<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>()
        where THandler : class, ICallbackHandler
    {
        Services.TryAddScoped<THandler>();
        return OnCallback(THandler.Prefix, context =>
            context.Services.GetRequiredService<THandler>().HandleAsync(context));
    }

    public CnetBuilder OnMessage<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>()
        where THandler : class, IMessageHandler
    {
        Services.TryAddScoped<THandler>();
        return OnMessage(context =>
            context.Services.GetRequiredService<THandler>().HandleAsync(context));
    }

    public CnetBuilder Use<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TMiddleware>()
        where TMiddleware : class, IUpdateMiddleware
    {
        Services.TryAddEnumerable(ServiceDescriptor.Scoped<IUpdateMiddleware, TMiddleware>());
        return this;
    }

    public CnetBuilder UseChatIsolation()
    {
        Services.Configure<CnetOptions>(static options => options.OrderByChat = true);
        Services.TryAddSingleton<ChatGatePool>();
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IUpdateMiddleware, ChatIsolationMiddleware>());
        return this;
    }

    public CnetBuilder UseLazyScopes()
    {
        var registrations = Services;
        Services.TryAddSingleton(provider => new LazyUpdateScopes(provider, registrations));
        return this;
    }

    public CnetBuilder UseReplayGuard()
    {
        Services.TryAddSingleton<IReplayGuard, InMemoryReplayGuard>();
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IUpdateMiddleware, ReplayGuardMiddleware>());
        return this;
    }

    public CnetBuilder UsePolling()
    {
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PollingService>());
        return this;
    }

    public CnetBuilder OnError(Func<ErrorContext, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Services.AddOptions<ErrorHandlers>().Configure(handlers => handlers.Handlers.Add(handler));
        return this;
    }

    public CnetBuilder OnMessage(Func<Telegram.Bot.Types.Message, bool> filter, Func<MessageContext, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(handler);
        return OnMessage(context => filter(context.Message) ? handler(context) : Task.CompletedTask);
    }

    public CnetBuilder OnState(string state, Func<MessageContext, Task> handler)
    {
        Services.AddOptions<RouterRegistrations>().Configure(registrations =>
            registrations.Actions.Add(router => router.AddStateHandler(state, handler)));
        EnsureRouterConfigured();
        return this;
    }

    public CnetBuilder OnAlbum(Func<AlbumContext, Task> handler)
    {
        Services.AddOptions<RouterRegistrations>().Configure(registrations =>
            registrations.Actions.Add(router => router.AddAlbumHandler(handler)));
        EnsureRouterConfigured();
        Services.TryAddSingleton<IAlbumStore, InMemoryAlbumStore>();
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IUpdateMiddleware, MediaGroupMiddleware>());
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AlbumFlushService>());
        return this;
    }

    public CnetBuilder UseRateLimit(int updatesPerMinutePerUser)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(updatesPerMinutePerUser, 1);
        Services.RemoveAll<IInboundRateLimiter>();
        Services.AddSingleton<IInboundRateLimiter>(new InboundRateLimitState(updatesPerMinutePerUser));
        RegisterRateLimitMiddleware();
        return this;
    }

    public CnetBuilder AddTexts(Action<TextCatalog> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var catalog = new TextCatalog();
        configure(catalog);
        Services.TryAddSingleton(catalog);
        return this;
    }

    private void RegisterRateLimitMiddleware()
    {
        for (var i = Services.Count - 1; i >= 0; i--)
        {
            var descriptor = Services[i];
            if (descriptor.ServiceType == typeof(IUpdateMiddleware)
                && descriptor.ImplementationType == typeof(InboundRateLimitMiddleware))
            {
                Services.RemoveAt(i);
            }
        }

        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IUpdateMiddleware, InboundRateLimitMiddleware>());
    }

    private void EnsureRouterConfigured()
    {
        Services.RemoveAll<CnetRouter>();
        Services.TryAddSingleton(provider =>
        {
            var router = new CnetRouter();
            var registrations = provider.GetRequiredService<IOptions<RouterRegistrations>>().Value;
            router.RegisterBatch(registrations.Actions);

            return router;
        });
    }
}

public sealed class RouterRegistrations
{
    public IList<Action<CnetRouter>> Actions { get; } = [];
}

/// <summary>
/// Builds the <c>ITelegramBotClient</c> seam on top of the cnet engine. Implemented by
/// <c>cnet.telegrambot</c> so the core package never references the engine, while
/// <see cref="CnetOptions.Transport"/> stays one switch for a caller.
/// </summary>
public interface ICnetEngineClientFactory
{
    ITelegramBotClient Create(HttpClient httpClient, CnetOptions options);
}
