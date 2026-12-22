using Cnet.Testing;
using Cnet.Throttling;
using Microsoft.Extensions.Options;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;

namespace Cnet.Tests;

public sealed class CnetClientTests
{
    [Fact]
    public async Task TheModerationAliasesSendTheirDocumentedCalls()
    {
        var bot = new FakeBotClient { Responder = request => request switch { _ => true } };
        var client = new CnetClient(
            bot,
            new NoopThrottle(),
            Options.Create(new CnetOptions { EnableOutboundThrottle = false }));

        await client.UnpinAsync(100, 53);
        await client.UnbanAsync(100, 7);

        Assert.Contains(bot.Requests, request => request is UnpinChatMessageRequest unpin && unpin.MessageId == 53 && unpin.ChatId!.ToString() == "100");
        Assert.Contains(bot.Requests, request => request is UnbanChatMemberRequest unban && unban.UserId == 7 && unban.ChatId!.ToString() == "100");
    }

    [Fact]
    public async Task GetMeRecoversAfterFailure()
    {
        var bot = new FakeBotClient();
        var attempts = 0;
        bot.Responder = request =>
        {
            if (request is not GetMeRequest)
            {
                return null;
            }

            attempts++;
            if (attempts == 1)
            {
                throw new ApiRequestException("transient", 400);
            }

            return new BotFullInfo { Id = 1, FirstName = "Bot", Username = "test_bot" };
        };
        var client = new CnetClient(
            bot,
            new NoopThrottle(),
            Options.Create(new CnetOptions { MaxSendAttempts = 1, EnableOutboundThrottle = false }));

        await Assert.ThrowsAsync<ApiRequestException>(() => client.GetMeAsync());
        var me = await client.GetMeAsync();

        Assert.Equal("test_bot", me.Username);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task GetMeCachesSuccessfulResultAcrossCallers()
    {
        var bot = new FakeBotClient
        {
            Responder = request => request is GetMeRequest
                ? new BotFullInfo { Id = 1, FirstName = "Bot", Username = "test_bot" }
                : null,
        };
        var client = new CnetClient(
            bot,
            new NoopThrottle(),
            Options.Create(new CnetOptions { EnableOutboundThrottle = false }));

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => client.GetMeAsync())));

        Assert.All(results, user => Assert.Equal("test_bot", user.Username));
        Assert.Single(bot.Requests.OfType<GetMeRequest>());
    }

    [Fact]
    public async Task EditOperationsUseOutboundThrottle()
    {
        var bot = new FakeBotClient();
        var throttle = new RecordingThrottle();
        var client = new CnetClient(
            bot,
            throttle,
            Options.Create(new CnetOptions { EnableOutboundThrottle = false }));

        await client.EditTextAsync(10, 1, "a");
        await client.EditCaptionAsync(10, 1, "b");
        await client.EditReplyMarkupAsync(10, 1, null);

        Assert.Equal([10L, 10L, 10L], throttle.ChatIds);
        Assert.Equal(3, bot.SentRequests.Count);
    }

    [Fact]
    public async Task DeepLinkEscapesPayload()
    {
        var bot = new FakeBotClient
        {
            Responder = request => request is GetMeRequest
                ? new BotFullInfo { Id = 1, FirstName = "Bot", Username = "my_bot" }
                : null,
        };
        var client = new CnetClient(
            bot,
            new NoopThrottle(),
            Options.Create(new CnetOptions { EnableOutboundThrottle = false }));

        Assert.Equal("https://t.me/my_bot?start=a%20b%26c%2Fd", await client.BuildDeepLinkAsync("a b&c/d"));
    }

    [Fact]
    public async Task SendMediaGroupMaterializesMediaOnce()
    {
        var bot = new FakeBotClient
        {
            Responder = request => request is SendMediaGroupRequest
                ? new[]
                {
                    new Message { Id = 1, Date = DateTime.UtcNow, Chat = new Chat { Id = 10 } },
                    new Message { Id = 2, Date = DateTime.UtcNow, Chat = new Chat { Id = 10 } },
                }
                : null,
        };
        var throttle = new RecordingThrottle();
        var client = new CnetClient(
            bot,
            throttle,
            Options.Create(new CnetOptions { EnableOutboundThrottle = false }));
        var enumerations = 0;

        IEnumerable<IAlbumInputMedia> Media()
        {
            enumerations++;
            yield return new InputMediaPhoto(InputFile.FromString("file"));
        }

        var count = await client.SendMediaGroupAsync(10, Media());

        Assert.Equal(2, count);
        Assert.Equal(1, enumerations);
        Assert.Equal([10L], throttle.ChatIds);
    }

    private sealed class NoopThrottle : IOutboundThrottle
    {
        public Task WaitAsync(long chatId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingThrottle : IOutboundThrottle
    {
        public List<long> ChatIds { get; } = [];

        public Task WaitAsync(long chatId, CancellationToken cancellationToken = default)
        {
            ChatIds.Add(chatId);
            return Task.CompletedTask;
        }
    }
}
