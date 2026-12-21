using BenchmarkDotNet.Running;

namespace Cnet.Benchmarks;

public static class Program
{
    public static async Task Main(string[] args)
    {
        if (args is ["--stress", ..])
        {
            await LoadTest.RunAsync(args);
            return;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }
}
