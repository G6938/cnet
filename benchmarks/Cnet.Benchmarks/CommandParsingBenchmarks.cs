using BenchmarkDotNet.Attributes;

namespace Cnet.Benchmarks;

[MemoryDiagnoser]
public class CommandParsingBenchmarks
{
    private readonly string _text = "/broadcast hello there friends";

    [Benchmark(Baseline = true)]
    public string Legacy()
        => LegacyV17.TryParse(_text, out var command) ? command.Name + command.Arguments : string.Empty;

    [Benchmark]
    public string SpanBased()
        => Routing.CommandParser.TryParse(_text, out var command) ? command.Name + command.Arguments : string.Empty;

    [Benchmark]
    public bool SpanBasedNameOnly()
        => Routing.CommandParser.TryParse(_text, out var command) && command.NameSpan.SequenceEqual("broadcast");
}
