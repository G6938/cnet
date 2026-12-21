using BenchmarkDotNet.Attributes;
using Cnet.DependencyInjection;
using Cnet.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cnet.Benchmarks;

[MemoryDiagnoser]
public class StartupRoutingBenchmarks
{
    [Params(10, 100, 1000)]
    public int Routes { get; set; }

    [Benchmark(Baseline = true)]
    public CnetRouter DynamicRegistration()
    {
        var router = new CnetRouter();
        for (var i = 0; i < Routes; i++)
        {
            var name = "route" + i;
            router.AddCommand(name, static _ => Task.CompletedTask);
            router.AddCallback(name, static _ => Task.CompletedTask);
        }

        return router;
    }

    [Benchmark]
    public CnetRouter BatchedRegistration()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var builder = services.AddCnet(o => o.BotToken = "123456:benchmark");
        for (var i = 0; i < Routes; i++)
        {
            var name = "route" + i;
            builder.OnCommand(name, static _ => Task.CompletedTask);
            builder.OnCallback(name, static _ => Task.CompletedTask);
        }

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<CnetRouter>();
    }
}
