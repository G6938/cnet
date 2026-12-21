"""Shared type mapping between the Bot API snapshot and the C# models.

One place decides how a documented type becomes a C# type, so the model generator and the method
generator can never disagree. Anything the engine does not model yet maps to `JsonElement`, which is
visible by design rather than hidden behind a default.
"""

import json
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parent.parent
SNAPSHOT = ROOT / "schema" / "telegram-bot-api-10.5.json"

# Documented type -> the handwritten model that already covers it.
HANDWRITTEN = {
    "Message": ("BotMessage", "Cnet.BotApi"),
    "User": ("BotUser", "Cnet.BotApi"),
    "Chat": ("BotChat", "Cnet.BotApi"),
    "ChatFullInfo": ("BotChat", "Cnet.BotApi"),
    "File": ("BotFile", "Cnet.BotApi"),
    "WebhookInfo": ("BotWebhookInfo", "Cnet.BotApi"),
    "ChatMember": ("BotChatMember", "Cnet.BotApi"),
    "ChatInviteLink": ("BotChatInviteLink", "Cnet.BotApi"),
    "ChatAdminRights": ("BotChatAdminRights", "Cnet.BotApi"),
    "ChatPermissions": ("BotChatPermissions", "Cnet.BotApi"),
    "MessageId": ("BotMessageId", "Cnet.BotApi"),
    "Update": ("BotUpdate", "Cnet.BotApi"),
    "BotFullInfo": ("BotUser", "Cnet.BotApi"),
    "CallbackQuery": ("BotCallbackQuery", "Cnet.BotApi"),
    "InlineKeyboardButton": ("BotInlineKeyboardButton", "Cnet.BotApi"),
    "ReplyParameters": ("BotReplyParameters", "Cnet.BotApi"),
    "LinkPreviewOptions": ("BotLinkPreviewOptions", "Cnet.BotApi"),
    "InlineKeyboardMarkup": ("BotReplyMarkup", "Cnet.BotApi"),
    "ReplyKeyboardMarkup": ("BotReplyMarkup", "Cnet.BotApi"),
    "ReplyKeyboardRemove": ("BotReplyMarkup", "Cnet.BotApi"),
    "ForceReply": ("BotReplyMarkup", "Cnet.BotApi"),
    "InputMedia": ("BotInputMedia", "Cnet.BotApi"),
    "InputMediaPhoto": ("BotInputMedia", "Cnet.BotApi"),
    "InputMediaVideo": ("BotInputMedia", "Cnet.BotApi"),
    "InputMediaAudio": ("BotInputMedia", "Cnet.BotApi"),
    "InputMediaDocument": ("BotInputMedia", "Cnet.BotApi"),
    "InputMediaAnimation": ("BotInputMedia", "Cnet.BotApi"),
}

SCALARS = {
    "Integer": "long?",
    "String": "string?",
    "Boolean": "bool?",
    "Float": "double?",
    # "True" is the reference's marker for a field whose presence is the flag; it carries a boolean.
    "True": "bool?",
}

# Unions the engine does model, because they are the same three shapes everywhere they appear.
UNIONS = {
    "InlineKeyboardMarkup or ReplyKeyboardMarkup or ReplyKeyboardRemove or ForceReply": "BotReplyMarkup?",
    # A file is either a reference Telegram already holds or bytes this client uploads; the record
    # carries the reference and the upload overloads replace it with the multipart part.
    "InputFile": "string?",
    "InputFile or String": "string?",
}

GENERATED_NAMESPACE = "Cnet.BotApi.Models"


def load() -> dict:
    return json.loads(SNAPSHOT.read_text(encoding="utf-8"))


def documented(document: dict) -> set[str]:
    return {type_["name"] for type_ in document["types"]}


def generated_name(type_name: str) -> str:
    """`Bot` + the documented name, so a generated model never collides with another library's type.

    A documented name can also carry stray words ("Accent colors"), so non-identifier characters are
    folded into PascalCase.
    """
    cleaned = re.sub(r"[^0-9A-Za-z]+", " ", type_name).strip()
    parts = [part for part in cleaned.split(" ") if part]
    name = "".join(part[:1].upper() + part[1:] for part in parts) or "Unnamed"
    return name if name.startswith("Bot") else "Bot" + name


def model_of(type_name: str, names: set[str]) -> str | None:
    """C# type for a documented type name, or None when it is not modelled."""
    if type_name in HANDWRITTEN:
        return HANDWRITTEN[type_name][0]
    if type_name in names:
        return generated_name(type_name)
    return None


def csharp(bot_type: str, names: set[str], *, parameter: str | None = None, required: bool = False) -> str:
    """C# field or parameter type, with `?` for anything that can be absent.

    A parameter the reference marks required loses its `?`, so the compiler enforces the contract
    instead of Telegram returning 400.
    """
    typed = _csharp(bot_type, names, parameter)
    return typed.rstrip("?") if required else typed


def _csharp(bot_type: str, names: set[str], parameter: str | None) -> str:
    bot_type = bot_type.strip()

    if bot_type in SCALARS:
        return SCALARS[bot_type]
    if bot_type == "Integer or String":
        # Every use of this union in Bot API 10.5 is a chat reference, which may be an id or a
        # @username; BotChatId carries both without a lookup step.
        return "BotChatId?"
    if bot_type in UNIONS:
        return UNIONS[bot_type]
    if bot_type.endswith("[]"):
        return csharp("Array of " + bot_type[:-2], names, parameter=parameter)

    if bot_type.startswith("Array of "):
        inner = bot_type[len("Array of "):].strip().rstrip(".")
        if inner.startswith("InputMedia"):
            return "BotInputMedia[]?"
        scalar = {"Integer": "long", "String": "string", "MessageId": "int", "Update": "BotUpdate"} .get(inner)
        if scalar:
            return scalar + "[]?"
        model = model_of(inner, names)
        if model:
            return model + "[]?"
        return "JsonElement?"
    model = model_of(bot_type, names)
    if model:
        return model + "?"
    return "JsonElement?"
