using System.Collections.Concurrent;
using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// 增强结果缓存。TTL 由调用方传入。
/// 关键：**null（增强失败）也缓存**，避免短时间内反复判定。
/// </summary>
internal sealed class SpotifyEnrichmentCache
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    private readonly record struct Entry(TrackInfo? Value, DateTimeOffset StoredAt);

    public bool TryGet(string key, DateTimeOffset now, int ttlMs, out TrackInfo? value)
    {
        value = null;
        if (!_entries.TryGetValue(key, out var e)) return false;
        if ((now - e.StoredAt).TotalMilliseconds > ttlMs) return false;
        value = e.Value;
        return true;
    }

    public void Set(string key, TrackInfo? value, DateTimeOffset now)
        => _entries[key] = new Entry(value, now);
}
