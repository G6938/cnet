using Cnet.AspNetCore;
using Cnet.DependencyInjection;
using Cnet.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cnet.Tests;

public sealed class OptionsValidationTests
{
    [Fact]
    public void CnetOptionsRejectInvalidConfiguration()
    {
        AssertInvalid<CnetOptions>(services => services.AddCnet(options => options.BotToken = ""));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.UpdateQueueCapacity = 0;
        }));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.WorkerConcurrency = 0;
        }));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.MaxSendAttempts = 0;
        }));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.PollingTimeoutSeconds = -1;
        }));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.OutboundGlobalPerSecond = 0;
        }));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.OutboundPerChatIntervalMilliseconds = -1;
        }));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.AlbumFlushDelayMilliseconds = -1;
        }));
        AssertInvalid<CnetOptions>(services => services.AddCnet(options =>
        {
            options.BotToken = "123456:test-token";
            options.ApiBaseUrl = "not-a-uri";
        }));
    }

    [Fact]
    public void RedisOptionsRejectInvalidConfiguration()
    {
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(_ => { }));
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(options =>
            {
                options.ConnectionString = "localhost:6379";
                options.KeyPrefix = "";
            }));
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(options =>
            {
                options.ConnectionString = "localhost:6379";
                options.StreamName = "";
            }));
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(options =>
            {
                options.ConnectionString = "localhost:6379";
                options.ConsumerGroup = "";
            }));
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(options =>
            {
                options.ConnectionString = "localhost:6379";
                options.StreamMaxLength = 0;
            }));
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(options =>
            {
                options.ConnectionString = "localhost:6379";
                options.ReplayWindow = TimeSpan.Zero;
            }));
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(options =>
            {
                options.ConnectionString = "localhost:6379";
                options.SessionLifetime = TimeSpan.Zero;
            }));
        AssertInvalid<CnetRedisOptions>(services =>
            services.AddCnet(options => options.BotToken = "123456:test-token").UseRedis(options =>
            {
                options.ConnectionString = "localhost:6379";
                options.PendingClaimIdle = TimeSpan.Zero;
            }));
    }

    [Fact]
    public void WebhookOptionsRejectInvalidConfiguration()
    {
        AssertInvalid<CnetWebhookOptions>(services => services.AddCnetWebhook(options =>
        {
            options.SecretToken = "";
            options.AutoRegister = false;
        }));
        AssertInvalid<CnetWebhookOptions>(services => services.AddCnetWebhook(options =>
        {
            options.SecretToken = "secret";
            options.Path = "webhook";
            options.AutoRegister = false;
        }));
        AssertInvalid<CnetWebhookOptions>(services => services.AddCnetWebhook(options =>
        {
            options.SecretToken = "secret";
            options.MaxConnections = 0;
            options.AutoRegister = false;
        }));
        AssertInvalid<CnetWebhookOptions>(services => services.AddCnetWebhook(options =>
        {
            options.SecretToken = "secret";
            options.AutoRegister = true;
            options.PublicUrl = null;
        }));
        AssertInvalid<CnetWebhookOptions>(services => services.AddCnetWebhook(options =>
        {
            options.SecretToken = "secret";
            options.AutoRegister = true;
            options.PublicUrl = "not-a-uri";
        }));

        var services = new ServiceCollection();
        services.AddCnetWebhook(options =>
        {
            options.SecretToken = "secret";
            options.AutoRegister = false;
        });
        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<IOptions<CnetWebhookOptions>>().Value);
    }

    [Fact]
    public void RateLimitRejectsNonPositiveLimits()
    {
        var services = new ServiceCollection();
        var builder = services.AddCnet(options => options.BotToken = "123456:test-token");

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseRateLimit(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseRedisRateLimit(0));
    }

    private static void AssertInvalid<TOptions>(Action<IServiceCollection> configure)
        where TOptions : class
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<TOptions>>().Value);
    }
}
