using Cnet.BotApi;

var token = Environment.GetEnvironmentVariable("BOT_TOKEN")
    ?? throw new InvalidOperationException("Set the BOT_TOKEN environment variable.");
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
var client = new BotClient(token, http);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    stop.Cancel();
};

var me = await client.GetMeAsync(stop.Token);
Console.WriteLine($"Bot identity resolved: id={me.Id}, username={me.Username}");
Console.WriteLine("Press Ctrl+C to stop.");
int? offset = null;
try
{
    while (!stop.IsCancellationRequested)
    {
        var updates = await client.GetUpdatesAsync(offset, timeout: 30, stop.Token);
        foreach (var update in updates)
        {
            if (update.Message is { Text: { } text } message)
            {
                await client.SendMessageAsync(message.Chat.Id, "Echo: " + text, stop.Token);
            }

            offset = checked(update.UpdateId + 1);
        }
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
}
