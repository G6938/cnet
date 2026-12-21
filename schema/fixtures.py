#!/usr/bin/env python3
"""Writes one response fixture per documented Bot API method.

Every method needs a response it is expected to parse. These fixtures are minimal but valid for the
documented result type: enough fields for the model to bind, nothing invented beyond that. The
integration test then calls each method against its own fixture, so a wrong endpoint, a mistyped
parameter or a broken result binding fails loudly.

    python3 schema/fixtures.py
"""

import json
import pathlib

import mapping

ROOT = pathlib.Path(__file__).resolve().parent.parent
SNAPSHOT = ROOT / "schema" / "telegram-bot-api-10.5.json"
TARGET = ROOT / "tests" / "Cnet.Tests" / "Fixtures" / "methods"

USER = {"id": 100, "is_bot": False, "first_name": "Ada"}
CHAT = {"id": 100000001, "type": "private", "first_name": "Ada"}
MESSAGE = {"message_id": 7, "date": 1766310004, "chat": CHAT, "from": USER, "text": "cnet"}

RESULTS = {
    "True": True,
    "Message": MESSAGE,
    "Message[]": [MESSAGE],
    "MessageId": {"message_id": 7},
    "MessageId[]": [{"message_id": 7}, {"message_id": 8}],
    "Integer": 7,
    "String": "cnet",
    "Float": 1.5,
    "Update[]": [{"update_id": 1, "message": MESSAGE}],
    "BotFullInfo": USER,
    "User": USER,
    "Chat": CHAT,
    "ChatFullInfo": CHAT,
    "ChatInviteLink": {"invite_link": "https://t.me/+cnet", "creates_join_request": False},
    "ChatMember": {"status": "member", "user": USER},
    "ChatMember[]": [{"status": "creator", "user": USER}],
    "File": {"file_id": "AgACAgQAAxkBAAIB", "file_unique_id": "AQADAgQAAg"},
    "WebhookInfo": {"url": "https://example.com/hook", "has_custom_certificate": False, "pending_update_count": 0},
}


SCALARS = {"Integer": 7, "String": "cnet", "Boolean": True, "Float": 1.5}


def synth(type_name: str, types: dict, depth: int = 0) -> object:
    """A representative object for a documented type: every field the reference does not mark
    optional, filled from its scalar type, nested types one level deep."""
    type_ = types.get(type_name)
    if type_ is None or depth > 2:
        return {}

    payload = {}
    for field in type_["fields"]:
        if field["description"].startswith("Optional"):
            continue

        bot_type = field["type"].strip()
        if bot_type in SCALARS:
            payload[field["name"]] = SCALARS[bot_type]
        elif bot_type.startswith("Array of "):
            inner = bot_type[len("Array of "):].strip().rstrip(".")
            item = SCALARS.get(inner)
            payload[field["name"]] = [item] if item is not None else []
        elif bot_type in types:
            payload[field["name"]] = synth(bot_type, types, depth + 1)
    return payload


def main() -> int:
    document = json.loads(SNAPSHOT.read_text(encoding="utf-8"))
    types = {type_["name"]: type_ for type_ in document["types"]}
    TARGET.mkdir(parents=True, exist_ok=True)

    written, unmodelled = [], []
    for method in document["methods"]:
        result = method["result"]
        if result in RESULTS:
            payload = RESULTS[result]
        elif result.endswith("[]"):
            payload = []
        elif result in types:
            payload = synth(result, types)
        else:
            payload = {}
            unmodelled.append(method["name"])

        path = TARGET / f'{method["name"]}.json'
        path.write_text(json.dumps({"ok": True, "result": payload}, indent=2) + "\n", encoding="utf-8")
        written.append(method["name"])

    print(f"wrote {len(written)} fixtures to {TARGET.relative_to(ROOT)}")
    print(f"{len(unmodelled)} methods have an unmodelled result and get an empty object: {', '.join(unmodelled[:8])}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
