using System.Diagnostics;

namespace Cnet;

public static class CnetDiagnostics
{
    public const string ActivitySourceName = "Cnet";
    private static readonly string Version = GetVersion();

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName, Version);

    internal static Activity? StartUpdateActivity(Telegram.Bot.Types.Update update)
    {
        var activity = ActivitySource.StartActivity("cnet.update", ActivityKind.Consumer);
        if (activity is null)
        {
            return null;
        }

        activity.SetTag("cnet.update.id", update.Id);
        activity.SetTag("cnet.update.type", update.Type.ToString());

        var chatId = update.Message?.Chat.Id ?? update.EditedMessage?.Chat.Id ?? update.CallbackQuery?.Message?.Chat.Id;
        if (chatId is long id)
        {
            activity.SetTag("cnet.chat.id", id);
        }

        return activity;
    }

    private static string GetVersion()
    {
        var version = typeof(CnetDiagnostics).Assembly.GetName().Version;
        return version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }
}
