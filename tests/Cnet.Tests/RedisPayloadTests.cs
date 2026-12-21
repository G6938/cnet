using Cnet.Redis;
using Cnet.Testing;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// The upgrade contract for everything cnet keeps in Redis: writes are versioned, reads accept both
/// the versioned envelope and the pre-1.8 bare payload, so an upgrade never needs a flush.
/// </summary>
public sealed class RedisPayloadTests
{
    [Fact]
    public void AnUpdateIsWrittenWithAVersionAndUnwrapsToTheSameObject()
    {
        var update = Sample();

        var payload = RedisPayloads.WriteUpdate(update);

        Assert.StartsWith("{\"v\":1,\"u\":", payload, StringComparison.Ordinal);
        Assert.Equal(RedisPayloads.CurrentVersion, RedisPayloads.VersionOf(payload));

        Assert.True(RedisPayloads.TryReadUpdate(payload, out var read, out var legacy));
        Assert.False(legacy);
        Assert.Equal(update.Id, read!.Id);
        Assert.Equal("hello", read.Message!.Text);
    }

    [Fact]
    public void APreVersionedPayloadStillReads()
    {
        const string legacyPayload = """
            {"update_id":42,"message":{"message_id":7,"date":1766310004,"chat":{"id":100,"type":"private"},"text":"legacy"}}
            """;

        Assert.True(RedisPayloads.TryReadUpdate(legacyPayload, out var read, out var legacy));
        Assert.True(legacy);
        Assert.Equal(42, read!.Id);
        Assert.Equal("legacy", read.Message!.Text);
        Assert.Equal(0, RedisPayloads.VersionOf(legacyPayload));
    }

    [Fact]
    public void AFutureVersionIsReadBestEffortInsteadOfDiscarded()
    {
        var payload = RedisPayloads.WriteUpdate(Sample()).Replace("{\"v\":1", "{\"v\":9", StringComparison.Ordinal);

        Assert.Equal(9, RedisPayloads.VersionOf(payload));
        Assert.True(RedisPayloads.TryReadUpdate(payload, out var read, out _));
        Assert.Equal("hello", read!.Message!.Text);
    }

    [Fact]
    public void MalformedPayloadsAreReportedAndNotThrown()
    {
        Assert.False(RedisPayloads.TryReadUpdate("not json", out _, out _));
        Assert.False(RedisPayloads.TryReadUpdate("{\"v\":1}", out _, out _));
        Assert.False(RedisPayloads.TryReadMessage("{\"v\":1,\"m\":null}", out _));
    }

    [Fact]
    public void AnAlbumMessageUsesTheSameEnvelope()
    {
        var message = Sample().Message!;

        var payload = RedisPayloads.WriteMessage(message);
        Assert.StartsWith("{\"v\":1,\"m\":", payload, StringComparison.Ordinal);

        Assert.True(RedisPayloads.TryReadMessage(payload, out var read));
        Assert.Equal(message.Id, read!.Id);
    }

    private static Update Sample() => new()
    {
        Id = 1,
        Message = new Message
        {
            Id = 7,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = 100, Type = ChatType.Private },
            Text = "hello",
        },
    };
}
