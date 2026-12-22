using System.Diagnostics;
using System.Text.Json;
using Cnet.BotApi;

namespace Cnet.Benchmarks;

/// <summary>
/// The floor: what one update costs with no framework at all — read the update from the wire bytes,
/// build the reply's JSON, parse the answer. Comparing cnet against this says how much of the time is
/// the framework and how much is JSON, which is the part no library can remove.
/// </summary>
internal static class RawFloor
{
    private static readonly byte[] Update = System.Text.Encoding.UTF8.GetBytes(
        """{"update_id":1,"message":{"message_id":1,"date":1,"chat":{"id":7,"type":"private","first_name":"A"},"from":{"id":7,"is_bot":false,"first_name":"A"},"text":"/ping","entities":[{"type":"bot_command","offset":0,"length":5}]}}""");

    private static readonly byte[] Reply = System.Text.Encoding.UTF8.GetBytes(
        """{"ok":true,"result":{"message_id":2,"date":1,"chat":{"id":7,"type":"private"},"text":"ok"}}""");

    public static async Task RunAsync(int count, int workers)
    {
        var perWorker = count / workers;
        var started = Stopwatch.GetTimestamp();
        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < perWorker; i++)
            {
                var update = BotClient.DeserializeUpdate(Update);
                var body = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["chat_id"] = update.Message!.Chat.Id, ["text"] = "ok" });
                using var document = JsonDocument.Parse(Reply);
                if (!document.RootElement.GetProperty("ok").GetBoolean() || body.Length == 0)
                {
                    throw new InvalidOperationException("unreachable");
                }
            }
        }));

        await Task.WhenAll(tasks).ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(started);
        var total = perWorker * workers;
        Console.WriteLine(FormattableString.Invariant($"raw floor updates={total} workers={workers} seconds={elapsed.TotalSeconds:F3} updates/s={total / elapsed.TotalSeconds:F0}"));
    }
}
