using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using StackExchange.Redis;

namespace Cnet.Tests;

public sealed class RedisFixture : IAsyncLifetime
{
    private Process? _process;
    private string? _logPath;

    public bool Available { get; private set; }

    public string SkipReason { get; private set; } = "redis-server is not available.";

    public IConnectionMultiplexer Connection { get; private set; } = null!;

    public IDatabase Database => Connection.GetDatabase();

    public async Task InitializeAsync()
    {
        var executable = FindRedisServer();
        if (executable is null)
        {
            return;
        }

        var port = GetFreePort();
        _logPath = Path.Combine(Path.GetTempPath(), $"cnet-redis-{Guid.NewGuid():N}.log");
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--bind");
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("--save");
        startInfo.ArgumentList.Add("");
        startInfo.ArgumentList.Add("--appendonly");
        startInfo.ArgumentList.Add("no");
        startInfo.ArgumentList.Add("--logfile");
        startInfo.ArgumentList.Add(_logPath);

        try
        {
            _process = Process.Start(startInfo);
        }
        catch (Exception)
        {
            return;
        }

        if (_process is null)
        {
            return;
        }

        _process.OutputDataReceived += static (_, _) => { };
        _process.ErrorDataReceived += static (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline && !_process.HasExited)
        {
            try
            {
                var configuration = ConfigurationOptions.Parse("127.0.0.1:" + port);
                configuration.AbortOnConnectFail = false;
                configuration.ConnectTimeout = 200;
                configuration.SyncTimeout = 200;
                var connection = await ConnectionMultiplexer.ConnectAsync(configuration);
                if (connection.IsConnected)
                {
                    Connection = connection;
                    Available = true;
                    return;
                }

                connection.Dispose();
            }
            catch (Exception)
            {
            }

            await Task.Delay(50);
        }

        Cleanup();
    }

    public async Task FlushAsync()
        => await Database.ExecuteAsync("FLUSHDB");

    public IServer GetServer()
        => Connection.GetServer(Connection.GetEndPoints()[0]);

    public async Task DisposeAsync()
    {
        if (Connection is not null)
        {
            await Connection.CloseAsync();
            Connection.Dispose();
        }

        Cleanup();

        if (_logPath is not null && File.Exists(_logPath))
        {
            File.Delete(_logPath);
        }
    }

    private void Cleanup()
    {
        if (_process is null)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(1000);
            }
        }
        catch (Exception)
        {
        }

        _process.Dispose();
        _process = null;
    }

    private static string? FindRedisServer()
    {
        var configured = Environment.GetEnvironmentVariable("CNET_REDIS_SERVER");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        foreach (var candidate in new[]
        {
            "/opt/homebrew/bin/redis-server",
            "/usr/local/bin/redis-server",
            "/usr/bin/redis-server",
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (path is null)
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "redis-server.exe" : "redis-server");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
