using System.Globalization;
using System.Text.Json.Serialization;
using Cnet.Sessions;

namespace Cnet.Tests;

public sealed class SessionConcurrencyTests
{
    [Fact]
    public async Task ConcurrentSessionWritesPreserveEveryField()
    {
        var storage = new InMemorySessionStorage();
        var session = new Session(storage, "session", CancellationToken.None);

        await Task.WhenAll(Enumerable.Range(0, 32).Select(index => Task.Run(() =>
            session.SetAsync("field" + index, index))));

        for (var index = 0; index < 32; index++)
        {
            Assert.Equal(index, await session.GetAsync<int>("field" + index));
        }
    }

    [Fact]
    public async Task ConcurrentStateAndDataWritesAreAtomic()
    {
        var storage = new InMemorySessionStorage();
        var session = new Session(storage, "session", CancellationToken.None);

        await Task.WhenAll(
            Enumerable.Range(0, 16)
                .Select(index => Task.Run(() => session.SetAsync("field" + index, index)))
                .Append(Task.Run(() => session.SetStateAsync("active"))));

        Assert.Equal("active", await session.GetStateAsync());
        for (var index = 0; index < 16; index++)
        {
            Assert.Equal(index, await session.GetAsync<int>("field" + index));
        }
    }

    [Fact]
    public async Task StorageUpdateIsAtomicUnderContention()
    {
        var storage = new InMemorySessionStorage();
        await storage.SetAsync("counter", "0");

        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => storage.UpdateAsync(
            "counter",
            current => (int.Parse(current ?? "0", CultureInfo.InvariantCulture) + 1)
                .ToString(CultureInfo.InvariantCulture)))));

        Assert.Equal("64", await storage.GetAsync("counter"));
    }

    [Fact]
    public async Task JsonTypeInfoOverloadsRoundTripWithoutReflection()
    {
        var storage = new InMemorySessionStorage();
        var session = new Session(storage, "session", CancellationToken.None);

        await session.SetAsync("name", "Ada", TestSessionJson.Default.String);

        Assert.Equal("Ada", await session.GetAsync("name", TestSessionJson.Default.String));
        Assert.Null(await session.GetAsync("missing", TestSessionJson.Default.String));
    }
}

[JsonSerializable(typeof(string))]
internal sealed partial class TestSessionJson : JsonSerializerContext;
