#!/usr/bin/env python3
"""Generates the remaining Bot API methods from the checked-in snapshot.

Every documented method must be callable. For a method whose parameters and result are modelled, the
generated signature is typed; for the rest the parameter or the result is `JsonElement`, which is the
honest way to say "this goes on the wire as-is". Handwritten methods are never regenerated: the
generator skips any method the engine already implements.

    python3 schema/emit.py            # write src/Cnet.BotApi/Generated/BotApi.Generated.cs
    python3 schema/emit.py --list     # print what would be generated
"""

import argparse
import json
import pathlib
import re
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import mapping

ROOT = pathlib.Path(__file__).resolve().parent.parent
SNAPSHOT = ROOT / "schema" / "telegram-bot-api-10.5.json"
TARGET = ROOT / "src" / "Cnet.BotApi" / "Generated" / "BotApi.Generated.cs"
TRANSPORT_TARGET = ROOT / "src" / "Cnet.BotApi" / "Generated" / "BotTransport.Generated.cs"
SOURCES = sorted((ROOT / "src" / "Cnet.BotApi").glob("BotClient*.cs"))

RESULT_SPECIALS = {
    "True": "bool",
    "Integer": "long",
    "String": "string",
    "Float": "double",
    "unknown": "JsonElement",
}


def pascal(name: str) -> str:
    head, *rest = name.split("_")
    return head[:1].upper() + head[1:] + "".join(part.capitalize() for part in rest)


KEYWORDS = {
    "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class",
    "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event",
    "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
    "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new",
    "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
    "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static",
    "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
    "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while", "var", "type",
}


def identifier(name: str) -> str:
    return "@" + name if name in KEYWORDS else name


def parameter_type(bot_type: str, name: str, names: set[str], required: bool = False) -> str:
    return mapping.csharp(bot_type, names, parameter=name, required=required)


def result_type(bot_type: str, names: set[str]) -> str:
    if bot_type in RESULT_SPECIALS:
        return RESULT_SPECIALS[bot_type]
    if " or " in bot_type or ", " in bot_type:
        return "JsonElement"
    return mapping.csharp(bot_type, names).rstrip("?")


def handwritten_methods() -> set[str]:
    """Methods a person wrote by hand. A stream overload is not one of them: it adds a multipart
    shape beside the generated reference-form method, so treating it as handwritten would delete the
    generated method the rest of the API calls."""
    found = set()
    for source in SOURCES:
        for match in re.finditer(r"public (?:async )?Task<[^\n]*?> (\w+)Async\(([^)]*)\)", source.read_text(encoding="utf-8")):
            if re.search(r"\bStream\b", match.group(2)):
                continue
            name = match.group(1)
            found.add(name[0].lower() + name[1:])
    return found


def handwritten_record_names() -> set[str]:
    found = set()
    for source in SOURCES:
        found.update(re.findall(r"(?:public|internal) sealed record (\w+Request)\b", source.read_text(encoding="utf-8")))
    return found


def render(document: dict, skip: set[str]) -> tuple[str, list[str]]:
    names = mapping.documented(document)
    methods = [m for m in document["methods"] if m["name"] not in skip]
    taken = handwritten_record_names() | {"ChatIdRequest", "SendMediaRequest", "GetUpdatesRequest"}
    method_blocks, transport_blocks, record_blocks, context_entries = [], [], [], []
    result_types_used: set[str] = set()
    emitted = []
    used_record_names: set[str] = set()

    for method in sorted(methods, key=lambda m: m["name"]):
        record = pascal(method["name"]) + "Request"
        if record in taken or record in used_record_names:
            record = pascal(method["name"]) + "MethodRequest"
        if record in taken or record in used_record_names:
            print(f"skipping {method['name']}: record name {record} is taken", file=sys.stderr)
            continue
        used_record_names.add(record)

        # Required parameters first (chat_id before the rest of them), then the optional ones: C#
        # refuses a required parameter after an optional one.
        parameters = sorted(
            method["parameters"],
            key=lambda p: (not p["required"], p["name"] != "chat_id"))
        properties, arguments, signature = [], [], []
        for parameter in parameters:
            typed = parameter_type(parameter["type"], parameter["name"], names, parameter["required"])
            local = identifier(parameter["name"])
            modifier = "required " if parameter["required"] else ""
            properties.append(f"    public {modifier}{typed} {pascal(parameter['name'])} {{ get; init; }}")
            arguments.append(f"                {pascal(parameter['name'])} = {local},")
            signature.append(f"{typed} {local}" if parameter["required"] else f"{typed} {local} = default")

        result = method["result"]
        result_csharp = result_type(result, names)
        result_types_used.add(result_csharp)

        method_blocks.append(f'''    /// <summary>{method["summary"].split(".")[0]}.</summary>
    public Task<{result_csharp}> {pascal(method["name"])}Async(
        {", ".join(signature)}{", " if signature else ""}CancellationToken cancellationToken = default)
        => SendGeneratedAsync<{record}, {result_csharp}>(
            "{method["name"]}",
            new {record}
            {{
{chr(10).join(arguments)}
            }},
            cancellationToken);''')

        transport_blocks.append(f'''    /// <summary>{method["summary"].split(".")[0]}.</summary>
    public Task<{result_csharp}> {pascal(method["name"])}Async(
        {", ".join(signature)}{", " if signature else ""}CancellationToken cancellationToken = default)
        => CallAsync<{record}, {result_csharp}>(
            "{method["name"]}",
            new {record}
            {{
{chr(10).join(arguments)}
            }},
            cancellationToken);''')

        record_blocks.append(f'''internal sealed record {record}
{{
{chr(10).join(properties) if properties else "    // no parameters"}
}}''')
        context_entries.append(
            f'[JsonSerializable(typeof({record}))]')
        emitted.append(method["name"])

    for used in sorted(result_types_used):
        context_entries.append(f'[JsonSerializable(typeof(ApiResponse<{used}>))]')

    # A context must cover the whole object graph it serialises, so every generated model joins it.
    models_file = ROOT / "schema" / "generated-models.txt"
    if models_file.exists():
        for model in models_file.read_text(encoding="utf-8").split():
            context_entries.append(f'[JsonSerializable(typeof({model}))]')

    deduped = list(dict.fromkeys(context_entries))

    body = '''// <auto-generated>
// Generated by schema/emit.py from schema/telegram-bot-api-{version}.json.
// Do not edit by hand: change the snapshot and regenerate.
// </auto-generated>

#nullable enable

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Cnet.BotApi;

public partial class BotClient
{{
{methods}
}}

{records}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
{contexts}
internal sealed partial class GeneratedJsonContext : JsonSerializerContext;

public sealed partial class BotClient
{{
    /// <summary>
    /// Entry point for the generated methods; the handwritten ones call <c>SendAsync</c> directly.
    /// Both type infos are resolved from the generated context by type, so a generated method never
    /// depends on a generated property name.
    /// </summary>
    private Task<T> SendGeneratedAsync<TRequest, T>(string method, TRequest payload, CancellationToken token)
        where TRequest : class
        => SendAsync(
            method,
            payload,
            (JsonTypeInfo<TRequest>)GeneratedJsonContext.Default.GetTypeInfo(typeof(TRequest))!,
            (JsonTypeInfo<ApiResponse<T>>)GeneratedJsonContext.Default.GetTypeInfo(typeof(ApiResponse<T>))!,
            token);
}}
'''.format(
        version=document["botApi"],
        methods="\n\n".join(method_blocks),
        records="\n\n".join(record_blocks),
        contexts="\n".join(dict.fromkeys(context_entries)),
    )
    transport_body = '''// <auto-generated>
// Generated by schema/emit.py from schema/telegram-bot-api-{version}.json.
// Do not edit by hand: change the snapshot and regenerate.
// </auto-generated>

#nullable enable

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Cnet.Contracts;

namespace Cnet.BotApi;

/// <summary>
/// The typed Bot API, generated from the schema, laid over any <see cref="IBotTransport"/>. A caller
/// with the raw transport contract can make real typed calls — no method names, no hand-written JSON —
/// and every parameter, default and result type here comes from the same snapshot as the engine.
/// Methods that carry a local file stay on <see cref="BotClient"/>, because a file needs a streaming
/// transport rather than a JSON body.
/// </summary>
public sealed partial class BotTransportApi(IBotTransport transport)
{{
    private readonly IBotTransport _transport = transport ?? throw new ArgumentNullException(nameof(transport));

{methods}
}}

public sealed partial class BotTransportApi
{{
    private async Task<T> CallAsync<TRequest, T>(string method, TRequest payload, CancellationToken cancellationToken)
        where TRequest : class
    {{
        var requestType = (JsonTypeInfo<TRequest>)GeneratedJsonContext.Default.GetTypeInfo(typeof(TRequest))!;
        var body = JsonSerializer.SerializeToElement(payload, requestType);
        var result = await _transport.SendRawAsync(method, body, cancellationToken).ConfigureAwait(false);
        return Convert<T>(result);
    }}

    /// <summary>
    /// The result object as the documented type. Everything the schema documents resolves through the
    /// generated metadata; the primitives it can also document are read directly, and a missing model
    /// fails loudly instead of binding to half a result.
    /// </summary>
    private static T Convert<T>(JsonElement result)
    {{
        if (typeof(T) == typeof(JsonElement))
        {{
            return (T)(object)result;
        }}

        if (GeneratedJsonContext.Default.GetTypeInfo(typeof(T)) is JsonTypeInfo<T> info)
        {{
            return JsonSerializer.Deserialize(result.GetRawText(), info)!;
        }}

        return typeof(T) switch
        {{
            _ when typeof(T) == typeof(bool) => (T)(object)result.GetBoolean(),
            _ when typeof(T) == typeof(string) => (T)(object)(result.GetString() ?? string.Empty),
            _ when typeof(T) == typeof(long) => (T)(object)result.GetInt64(),
            _ when typeof(T) == typeof(int) => (T)(object)result.GetInt32(),
            _ => throw new NotSupportedException(
                $"'{{typeof(T).Name}}' has no generated metadata, so {{nameof(BotTransportApi)}} cannot bind it."),
        }};
    }}
}}
'''.format(version=document["botApi"], methods="\n\n".join(transport_blocks))

    return body, transport_body, emitted


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--list", action="store_true")
    arguments = parser.parse_args()

    document = json.loads(SNAPSHOT.read_text(encoding="utf-8"))
    skip = handwritten_methods()
    body, transport_body, emitted = render(document, skip)

    if arguments.list:
        print("\n".join(emitted))
        print(f"{len(emitted)} generated, {len(skip)} handwritten, {len(document['methods'])} documented")
        return 0

    TARGET.parent.mkdir(parents=True, exist_ok=True)
    TARGET.write_text(body, encoding="utf-8")
    print(f"wrote {TARGET.relative_to(ROOT)} with {len(emitted)} methods")
    TRANSPORT_TARGET.write_text(transport_body, encoding="utf-8")
    print(f"wrote {TRANSPORT_TARGET.relative_to(ROOT)} with {len(emitted)} typed transport methods")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
