using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Cnet.Pipeline;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.AspNetCore;

public static class CnetWebhookExtensions
{
    private const string SecretTokenHeader = "X-Telegram-Bot-Api-Secret-Token";

    public static IServiceCollection AddCnetWebhook(this IServiceCollection services, Action<CnetWebhookOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<CnetWebhookOptions>()
            .Configure(configure)
            .Validate(options => !string.IsNullOrWhiteSpace(options.SecretToken), "CnetWebhookOptions.SecretToken is required.")
            .Validate(
                options => !string.IsNullOrEmpty(options.Path) && options.Path.StartsWith('/'),
                "CnetWebhookOptions.Path must start with '/'.")
            .Validate(options => options.MaxConnections > 0, "CnetWebhookOptions.MaxConnections must be positive.")
            .Validate(
                options => !options.AutoRegister || !string.IsNullOrWhiteSpace(options.PublicUrl),
                "CnetWebhookOptions.PublicUrl is required when AutoRegister is enabled.")
            .Validate(
                options => !options.AutoRegister || Uri.TryCreate(options.PublicUrl, UriKind.Absolute, out _),
                "CnetWebhookOptions.PublicUrl must be an absolute URI when AutoRegister is enabled.")
            .ValidateOnStart();

        services.AddHostedService<WebhookRegistrationService>();
        return services;
    }

    public static IEndpointRouteBuilder MapCnetWebhook(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var options = endpoints.ServiceProvider.GetRequiredService<IOptions<CnetWebhookOptions>>().Value;
        endpoints.MapPost(options.Path, HandleAsync);
        return endpoints;
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<CnetWebhookOptions>>().Value;
        var presented = context.Request.Headers[SecretTokenHeader].ToString();

        if (!SecretsMatch(presented, options.SecretToken))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        Update? update;
        try
        {
            update = await JsonSerializer
                .DeserializeAsync(context.Request.Body, JsonBotSerializerContext.Default.Update, context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return;
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (update is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        try
        {
            var channel = context.RequestServices.GetRequiredService<IUpdateChannel>();
            await channel.EnqueueAsync(update, context.RequestAborted).ConfigureAwait(false);
            context.Response.StatusCode = StatusCodes.Status200OK;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
        }
        catch (Exception)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
    }

    private static bool SecretsMatch(string presented, string configured)
    {
        var configuredSpan = configured.AsSpan();
        var presentedSpan = presented.AsSpan();
        return configuredSpan.Length > 0
            && presentedSpan.Length == configuredSpan.Length
            && CryptographicOperations.FixedTimeEquals(
                MemoryMarshal.AsBytes(presentedSpan),
                MemoryMarshal.AsBytes(configuredSpan));
    }
}
