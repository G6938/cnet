namespace Cnet.TelegramBot;

/// <summary>
/// How much of a modelled message the adapter carries into Telegram.Bot's type.
/// </summary>
public enum AdapterModelFidelity
{
    /// <summary>
    /// Copy the fields the runtime routes on — id, date, chat, text, caption, sender, media group. The
    /// cheapest path, and the one that keeps the adapter as fast as the transport it replaces.
    /// </summary>
    Fast,

    /// <summary>
    /// Re-read the whole payload, so <c>photo</c>, <c>entities</c>, <c>reply_to_message</c> and every
    /// other field the contract keeps in extension data reach the handler. Costs one JSON round trip per
    /// message.
    /// </summary>
    Full,
}
