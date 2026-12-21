using BenchmarkDotNet.Attributes;
using Cnet.Routing;

namespace Cnet.Benchmarks;

/// <summary>
/// Startup cost of registering handlers one at a time (the API a user calls from Program.cs) versus
/// through the batched path the DI builder uses.
/// </summary>
[MemoryDiagnoser]
public class RegistrationBenchmarks
{
    [Params(100, 1000)]
    public int Routes { get; set; }

    private Action<CnetRouter>[] _registrations = null!;

    [GlobalSetup]
    public void Setup()
    {
        _registrations = new Action<CnetRouter>[Routes];
        for (var i = 0; i < Routes; i++)
        {
            var prefix = "menu:" + i;
            _registrations[i] = router => router.AddCallback(prefix, static _ => Task.CompletedTask);
        }
    }

    [Benchmark]
    public CnetRouter IndividualRegistrations()
    {
        var router = new CnetRouter();
        foreach (var registration in _registrations)
        {
            registration(router);
        }

        return router;
    }

    [Benchmark]
    public CnetRouter BatchedRegistrations()
    {
        var router = new CnetRouter();
        router.RegisterBatch(_registrations);
        return router;
    }
}
