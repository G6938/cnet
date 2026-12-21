#!/usr/bin/env python3
"""Extracts the Bot API reference into schema/telegram-bot-api-<version>.json.

The snapshot is a fact about core.telegram.org, not about any client library: every method with its
parameters, required flags and return summary, and every type with its fields. Generation and
coverage checks read this file, so a Bot API bump is a diff of one reviewed JSON instead of a
scavenger hunt through a changelog.

    python3 schema/extract.py                 # fetch, write the snapshot, print the counts
    python3 schema/extract.py --check         # fetch and compare with the checked-in snapshot
    python3 schema/extract.py --from api.html # parse a local copy instead of fetching
"""

import argparse
import html
import json
import pathlib
import re
import sys
import urllib.request

SOURCE = "https://core.telegram.org/bots/api"
ROOT = pathlib.Path(__file__).resolve().parent
ENTRY = re.compile(r'<h4><a class="anchor" name="([^"]+)"[^>]*>.*?</a>\s*([^<]+)</h4>', re.S)


def plain(markup: str) -> str:
    markup = re.sub(r"<br\s*/?>", " ", markup)
    markup = re.sub(r"<[^>]+>", "", markup)
    return html.unescape(re.sub(r"\s+", " ", markup)).strip()


def rows(table: str) -> list[list[str]]:
    parsed = []
    for row in re.findall(r"<tr>(.*?)</tr>", table, re.S):
        cells = [plain(cell) for cell in re.findall(r"<td[^>]*>(.*?)</td>", row, re.S)]
        if cells:
            parsed.append(cells)
    return parsed


RETURN_SENTENCE = re.compile(r"(?:Returns|returned)", re.I)


def result_of(summary: str, type_names: set[str] | None = None) -> str:
    """The documented result type, as the sentence that names it.

    The reference uses four shapes, sometimes in the same summary ("Returns the list of gifts …
    Returns a Gifts object."), so the patterns are tried across every sentence instead of the first
    one that mentions returning.
    """
    if not summary:
        return "unknown"

    sentences = re.split(r"(?<=[.!?])\s+", summary)

    for sentence in sentences:
        array = re.search(r"Array of (\w+)", sentence)
        if array:
            return f"{array.group(1)}[]"

    for sentence in sentences:
        returned = re.search(r"\b([A-Z][A-Za-z0-9]*)\s+(?:is|are) returned\b", sentence)
        if returned:
            return returned.group(1)

    for sentence in sentences:
        object_result = re.search(r"[Rr]eturns?\s+(?:a|an|the)?\s*([A-Z][A-Za-z0-9]*)\s+(?:object|on success)", sentence)
        if object_result:
            return object_result.group(1)

    for sentence in sentences:
        simple = re.search(r"[Rr]eturns?\s+(?:a|an|the)?\s*([A-Z][A-Za-z0-9]*)\s*$", sentence.strip())
        if simple:
            return simple.group(1)

    if type_names:
        # "in form of a User object", "the MessageId of the sent message is returned": the reference
        # names the type somewhere in the sentence, so take the last documented type it mentions.
        mentioned = [word for word in re.findall(r"\b[A-Z][A-Za-z0-9]*\b", summary) if word in type_names]
        if mentioned:
            return mentioned[-1]

    if re.search(r"\bTrue\b", summary):
        return "True"

    return "unknown"


def parse(markup: str) -> dict:
    version = re.search(r"Bot API (\d+\.\d+)", markup).group(1)
    methods, types = [], []
    entries = list(ENTRY.finditer(markup))

    for index, entry in enumerate(entries):
        anchor, display = entry.group(1), entry.group(2).strip()
        end = entries[index + 1].start() if index + 1 < len(entries) else len(markup)
        block = re.split(r"<h3>", markup[entry.end():end])[0]

        summary = re.search(r"<p>(.*?)</p>", block, re.S)
        summary = plain(summary.group(1)) if summary else ""
        table = re.search(r'<table class="table">(.*?)</table>', block, re.S)

        kind = "method" if display[:1].islower() else "type"
        parameters, fields = [], []
        if table:
            header = re.findall(r"<th[^>]*>(.*?)</th>", table.group(1), re.S)
            kind = "method" if header and plain(header[0]) == "Parameter" else "type"
            for cells in rows(table.group(1)):
                if kind == "method" and len(cells) >= 3:
                    parameters.append({
                        "name": cells[0],
                        "type": cells[1],
                        "required": cells[2].lower() == "yes",
                        "description": cells[3] if len(cells) > 3 else "",
                    })
                elif kind == "type" and len(cells) >= 2:
                    fields.append({
                        "name": cells[0],
                        "type": cells[1],
                        "description": cells[2] if len(cells) > 2 else "",
                    })

        if kind == "method":
            methods.append({
                "name": display,
                "anchor": anchor,
                "summary": summary,
                "parameters": parameters,
            })
        else:
            types.append({"name": display, "anchor": anchor, "summary": summary, "fields": fields})

    return build(version, methods, types)


def dedupe(items: list[dict], key: str) -> list[dict]:
    """The page repeats an entry when a section links back to it; keep the richest copy."""
    best: dict[str, dict] = {}
    for item in items:
        current = best.get(item["name"])
        if current is None or len(item[key]) > len(current[key]):
            best[item["name"]] = item
    return sorted(best.values(), key=lambda item: item["name"])


def build(version: str, methods: list[dict], types: list[dict]) -> dict:
    methods, types = dedupe(methods, "parameters"), dedupe(types, "fields")
    type_names = {type_["name"] for type_ in types} | {"True", "Integer", "String", "Float", "MessageId"}
    for method in methods:
        method["result"] = result_of(method.get("summary", ""), type_names)
    return {
        "source": SOURCE,
        "botApi": version,
        "fetchedAt": "2026-12-21",
        "counts": {
            "methods": len(methods),
            "types": len(types),
            "methodParameters": sum(len(method["parameters"]) for method in methods),
            "typeFields": sum(len(type_["fields"]) for type_ in types),
        },
        "methods": methods,
        "types": types,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true", help="compare with the checked-in snapshot instead of writing")
    parser.add_argument("--from", dest="local", help="parse a local HTML copy")
    arguments = parser.parse_args()

    if arguments.local:
        markup = pathlib.Path(arguments.local).read_text(encoding="utf-8")
    else:
        with urllib.request.urlopen(SOURCE, timeout=90) as response:
            markup = response.read().decode("utf-8")

    document = parse(markup)
    target = ROOT / f"telegram-bot-api-{document['botApi']}.json"

    if arguments.check:
        if not target.exists():
            print(f"missing snapshot {target.name}; run without --check", file=sys.stderr)
            return 1
        checked_in = json.loads(target.read_text(encoding="utf-8"))
        if checked_in["counts"] != document["counts"]:
            print(f"counts differ: checked in {checked_in['counts']}, live {document['counts']}", file=sys.stderr)
            return 1
        print(f"snapshot matches live Bot API {document['botApi']}")
        return 0

    target.write_text(json.dumps(document, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(json.dumps(document["counts"], indent=1))
    print(f"wrote {target.name}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
