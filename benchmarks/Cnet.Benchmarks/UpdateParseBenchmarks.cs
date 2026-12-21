using System.Text.Json;
using System.Text.Json.Serialization;
using BenchmarkDotNet.Attributes;
using Cnet.BotApi;

namespace Cnet.Benchmarks;

/// <summary>
/// The receive path parses every update. This measures what the "keep unknown fields" contract
/// costs against a model that models everything it knows and discards the rest, so the trade-off is
/// a number rather than an opinion.
/// </summary>
[MemoryDiagnoser]
public class UpdateParseBenchmarks
{
    private readonly byte[] _update = Fixture("updates/text.json");

    [Benchmark(Baseline = true)]
    public BotUpdate WithUnknownFieldsCaptured() => BotClient.DeserializeUpdate(_update);

    [Benchmark]
    public LeanUpdate WithUnknownFieldsDiscarded()
        => JsonSerializer.Deserialize(_update, LeanJson.Default.LeanUpdate)!;

    private static byte[] Fixture(string relativePath)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.ReadAllBytes(path);
    }
}

public sealed record LeanUpdate(long UpdateId, LeanMessage? Message);

public sealed record LeanMessage(int MessageId, string? Text);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(LeanUpdate))]
internal sealed partial class LeanJson : JsonSerializerContext;
