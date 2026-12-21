using System.Net;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Cnet.BotApi;
using Cnet.TelegramBot;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Benchmarks;

/// <summary>
/// Telegram.Bot versus the cnet engine on identical bytes: the same stub transport, the same
/// fixtures, the same warmup. Only the serialization and model layers differ, which is the part a
/// new client can actually win or lose.
/// </summary>
[MemoryDiagnoser]
public class ClientBenchmarks : IDisposable
{
    private const string Token = "123456:bench-token";

    private static readonly byte[] GetMeBody = Fixture("responses/get_me.json");
    private static readonly byte[] SendMessageBody = Fixture("responses/send_message.json");
    private static readonly byte[] GetUpdatesBody = Fixture("responses/get_updates.json");
    private static readonly byte[] UpdateBody = Fixture("updates/text.json");

    private readonly byte[] _updateBytes = UpdateBody;


    private TelegramBotClient _telegram = null!;
    private BotClient _cnet = null!;
    private TelegramBotAdapter _adapter = null!;
    private HttpClient _telegramHttp = null!;
    private HttpClient _cnetHttp = null!;
    private StubTransport _telegramTransport = null!;
    private StubTransport _cnetTransport = null!;

    [GlobalSetup]
    public void Setup()
    {
        _telegramTransport = new StubTransport(GetMeBody, SendMessageBody, GetUpdatesBody);
        _cnetTransport = new StubTransport(GetMeBody, SendMessageBody, GetUpdatesBody);

        _telegramHttp = new HttpClient(_telegramTransport);
        _cnetHttp = new HttpClient(_cnetTransport);

        _telegram = new TelegramBotClient(
            new TelegramBotClientOptions(Token) { RetryCount = 1, RetryThreshold = 0 },
            _telegramHttp);

        _cnet = new BotClient(Token, _cnetHttp, new Uri("https://api.telegram.org/"));
        _adapter = new TelegramBotAdapter(new BotClient(Token, _cnetHttp, new Uri("https://api.telegram.org/")));
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    public void Dispose()
    {
        _telegramHttp.Dispose();
        _cnetHttp.Dispose();
        _telegramTransport.Dispose();
        _cnetTransport.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark(Baseline = true)]
    public Task<BotFullInfo> TelegramBotGetMe() => _telegram.GetMe();

    [Benchmark]
    public Task<BotUser> CnetGetMe() => _cnet.GetMeAsync();

    [Benchmark]
    public Task<Message> TelegramBotSendMessage() => _telegram.SendMessage(new ChatId(1), "hello");

    [Benchmark]
    public Task<BotMessage> CnetSendMessage() => _cnet.SendMessageAsync(1, "hello");

    [Benchmark]
    public Task<Update[]> TelegramBotGetUpdates() => _telegram.GetUpdates();

    [Benchmark]
    public Task<BotUpdate[]> CnetGetUpdates() => _cnet.GetUpdatesAsync();

    [Benchmark]
    public Task<Message> AdapterSendMessage() => _adapter.SendMessage(new ChatId(1), "hello");

    [Benchmark]
    public Update TelegramBotParseUpdate() => JsonSerializer.Deserialize<Update>(_updateBytes.AsSpan(), JsonBotAPI.Options)!;

    [Benchmark]
    public BotUpdate CnetParseUpdate() => BotClient.DeserializeUpdate(_updateBytes);

    private static byte[] Fixture(string relativePath)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.ReadAllBytes(path);
    }

    /// <summary>Serves a fixed body per method with no recording, so both clients pay the same cost.</summary>
    private sealed class StubTransport(byte[] getMe, byte[] sendMessage, byte[] getUpdates) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path.EndsWith("/getMe", StringComparison.Ordinal) ? getMe
                : path.EndsWith("/sendMessage", StringComparison.Ordinal) ? sendMessage
                : getUpdates;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body),
            });
        }
    }
}
