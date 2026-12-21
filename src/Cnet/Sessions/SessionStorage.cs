using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Cnet.Sessions;

public interface ISessionStorage
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, TimeSpan? lifetime = null, CancellationToken cancellationToken = default);

    Task RemoveAsync(string key, CancellationToken cancellationToken = default);

    async Task UpdateAsync(
        string key,
        Func<string?, string?> update,
        TimeSpan? lifetime = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        cancellationToken.ThrowIfCancellationRequested();

        var current = await GetAsync(key, cancellationToken).ConfigureAwait(false);
        var next = update(current);
        if (next is null)
        {
            await RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SetAsync(key, next, lifetime, cancellationToken).ConfigureAwait(false);
        }
    }
}

public sealed class InMemorySessionStorage : ISessionStorage
{
    private const int LockCount = 64;
    private const int CleanupThreshold = 50_000;
    private readonly ConcurrentDictionary<string, (string Value, long ExpiresAt)> _entries = new(StringComparer.Ordinal);
    private readonly Lock[] _locks = CreateLocks();
    private int _writes;

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ReadEntry(key);
        return Task.FromResult(result);
    }

    public Task SetAsync(string key, string value, TimeSpan? lifetime = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (LockFor(key))
        {
            _entries[key] = (value, ExpiresAt(lifetime));
            CleanupIfNeeded();
        }

        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (LockFor(key))
        {
            _entries.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    public Task UpdateAsync(
        string key,
        Func<string?, string?> update,
        TimeSpan? lifetime = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        cancellationToken.ThrowIfCancellationRequested();

        lock (LockFor(key))
        {
            var current = ReadEntry(key);
            var next = update(current);
            if (next is null)
            {
                _entries.TryRemove(key, out _);
            }
            else
            {
                _entries[key] = (next, ExpiresAt(lifetime));
                CleanupIfNeeded();
            }
        }

        return Task.CompletedTask;
    }

    private string? ReadEntry(string key)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAt == 0 || entry.ExpiresAt > Environment.TickCount64)
            {
                return entry.Value;
            }

            ((ICollection<KeyValuePair<string, (string Value, long ExpiresAt)>>)_entries)
                .Remove(new KeyValuePair<string, (string Value, long ExpiresAt)>(key, entry));
        }

        return null;
    }

    private static long ExpiresAt(TimeSpan? lifetime)
        => lifetime is TimeSpan ttl ? Environment.TickCount64 + (long)ttl.TotalMilliseconds : 0;

    private Lock LockFor(string key)
        => _locks[(int)((uint)StringComparer.Ordinal.GetHashCode(key) % LockCount)];

    private static Lock[] CreateLocks()
    {
        var locks = new Lock[LockCount];
        for (var i = 0; i < locks.Length; i++)
        {
            locks[i] = new Lock();
        }

        return locks;
    }

    private void CleanupIfNeeded()
    {
        if (_entries.Count < CleanupThreshold || (Interlocked.Increment(ref _writes) & 1023) != 0)
        {
            return;
        }

        var now = Environment.TickCount64;
        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresAt != 0 && pair.Value.ExpiresAt <= now)
            {
                ((ICollection<KeyValuePair<string, (string Value, long ExpiresAt)>>)_entries).Remove(pair);
            }
        }
    }
}

public sealed class Session(ISessionStorage storage, string key, CancellationToken cancellationToken)
{
    private static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(48);

    internal sealed class SessionDocument
    {
        public string? State { get; set; }

        public Dictionary<string, JsonElement> Data { get; set; } = new(StringComparer.Ordinal);
    }

    public async Task<string?> GetStateAsync()
    {
        var document = await LoadAsync().ConfigureAwait(false);
        return document.State;
    }

    public Task SetStateAsync(string? state)
        => storage.UpdateAsync(
            key,
            payload =>
            {
                var document = Parse(payload);
                document.State = state;
                return Serialize(document);
            },
            DefaultLifetime,
            cancellationToken);

    [RequiresUnreferencedCode("JsonSerializer needs reflection metadata for T. Use the JsonTypeInfo overload in trimmed or Native AOT applications.")]
    [RequiresDynamicCode("JsonSerializer may need to generate code for T. Use the JsonTypeInfo overload in Native AOT applications.")]
    public async Task<T?> GetAsync<T>(string field)
    {
        var document = await LoadAsync().ConfigureAwait(false);
        return document.Data.TryGetValue(field, out var element)
            ? element.Deserialize<T>()
            : default;
    }

    public async Task<T?> GetAsync<T>(string field, JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        var document = await LoadAsync().ConfigureAwait(false);
        return document.Data.TryGetValue(field, out var element)
            ? element.Deserialize(typeInfo)
            : default;
    }

    [RequiresUnreferencedCode("JsonSerializer needs reflection metadata for T. Use the JsonTypeInfo overload in trimmed or Native AOT applications.")]
    [RequiresDynamicCode("JsonSerializer may need to generate code for T. Use the JsonTypeInfo overload in Native AOT applications.")]
    public Task SetAsync<T>(string field, T value)
    {
        var element = JsonSerializer.SerializeToElement(value);
        return storage.UpdateAsync(
            key,
            payload =>
            {
                var document = Parse(payload);
                document.Data[field] = element;
                return Serialize(document);
            },
            DefaultLifetime,
            cancellationToken);
    }

    public Task SetAsync<T>(string field, T value, JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        var element = JsonSerializer.SerializeToElement(value, typeInfo);
        return storage.UpdateAsync(
            key,
            payload =>
            {
                var document = Parse(payload);
                document.Data[field] = element;
                return Serialize(document);
            },
            DefaultLifetime,
            cancellationToken);
    }

    public Task ClearAsync() => storage.RemoveAsync(key, cancellationToken);

    private async Task<SessionDocument> LoadAsync()
    {
        var payload = await storage.GetAsync(key, cancellationToken).ConfigureAwait(false);
        return Parse(payload);
    }

    private static SessionDocument Parse(string? payload)
    {
        var document = payload is null
            ? new SessionDocument()
            : JsonSerializer.Deserialize(payload, SessionJsonContext.Default.SessionDocument) ?? new SessionDocument();
        if (document.Data is null)
        {
            document.Data = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }

        return document;
    }

    private static string Serialize(SessionDocument document)
        => JsonSerializer.Serialize(document, SessionJsonContext.Default.SessionDocument);
}

[JsonSerializable(typeof(Session.SessionDocument))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;
