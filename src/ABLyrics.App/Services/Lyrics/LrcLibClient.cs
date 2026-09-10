using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ABLyrics.App.Services.Lyrics;

internal sealed class LrcLibClient
{
    private readonly HttpClient _httpClient;

    public LrcLibClient(string userAgent)
    {
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri("https://lrclib.net/api/"),
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    /// <summary>
    /// 测试专用构造：通过 <see cref="HttpMessageHandler"/> 替身注入
    /// <see cref="HttpClient"/>，避免真实网络请求。
    /// </summary>
    internal LrcLibClient(HttpMessageHandler handler)
    {
        _httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://lrclib.net/api/"),
        };
    }

    public async Task<LrcLibLyricsResponse?> GetAsync(
        string trackName,
        string artistName,
        string? albumName,
        double? durationSeconds,
        CancellationToken cancellationToken = default)
    {
        // Spotify 常给繁体元数据；LRCLIB 简体条目更常有 synced。查询前统一 t2s。
        trackName = LyricsTextNormalizer.Normalize(trackName) ?? trackName;
        artistName = LyricsTextNormalizer.Normalize(artistName) ?? artistName;
        albumName = LyricsTextNormalizer.Normalize(albumName) ?? albumName;

        var query = $"get?track_name={Uri.EscapeDataString(trackName)}&artist_name={Uri.EscapeDataString(artistName)}";
        if (!string.IsNullOrWhiteSpace(albumName))
        {
            query += $"&album_name={Uri.EscapeDataString(albumName)}";
        }

        if (durationSeconds.HasValue)
        {
            query += $"&duration={durationSeconds.Value}";
        }

        using var response = await _httpClient.GetAsync(query, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<LrcLibLyricsResponse>(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 按 LRCLIB 绝对 id 拉取：<c>GET /api/get/{id}</c>。
    /// 覆盖项恢复必须走这条路径，不能用元数据精确匹配（同曲多条目时会拿到错误版本）。
    /// </summary>
    public async Task<LrcLibLyricsResponse?> GetByIdAsync(
        int lrclibId,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync($"get/{lrclibId}", cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<LrcLibLyricsResponse>(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 多候选搜索：调 LRCLIB <c>/api/search?q=...</c>（与官网搜索框一致的关键词检索）。
    /// 不用 track_name+artist_name 硬过滤——Spotify 英文艺人名会把中文曲库里的
    /// synced 条目全部滤掉，只留下同元数据的 plain-only。
    /// duration 是秒（float），统一换算为 ms。
    /// 任何错误（网络/非 2xx/JSON 损坏）一律返回空列表，让上层调用者自行兜底。
    /// </summary>
    public async Task<IReadOnlyList<LrcLibSearchHit>> SearchAsync(
        string trackName,
        string artistName,
        string? albumName,
        CancellationToken cancellationToken = default)
    {
        // albumName 保留参数以兼容调用方，但不参与 q= 构造（字段级 album 过滤过严）。
        _ = albumName;
        trackName = LyricsTextNormalizer.Normalize(trackName) ?? trackName;
        artistName = LyricsTextNormalizer.Normalize(artistName) ?? artistName;
        var q = BuildSearchQuery(trackName, artistName);
        if (string.IsNullOrWhiteSpace(q))
        {
            return Array.Empty<LrcLibSearchHit>();
        }

        var query = $"search?q={Uri.EscapeDataString(q)}";
        var wantedKey = TrackNameKey(trackName);

        try
        {
            using var response = await _httpClient.GetAsync(query, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Array.Empty<LrcLibSearchHit>();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var items = await JsonSerializer.DeserializeAsync<List<LrcLibSearchItem>>(
                stream,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (items is null || items.Count == 0)
            {
                return Array.Empty<LrcLibSearchHit>();
            }

            var hits = new List<LrcLibSearchHit>(items.Count);
            foreach (var item in items)
            {
                if (item is null) continue;
                // q= 常带回同专辑其它曲；曲名（t2s + 去后缀）不一致的直接丢掉。
                if (!string.IsNullOrEmpty(wantedKey)
                    && !string.Equals(TrackNameKey(item.TrackName), wantedKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                hits.Add(new LrcLibSearchHit(
                    Id: item.Id,
                    TrackName: item.TrackName ?? string.Empty,
                    ArtistName: item.ArtistName ?? string.Empty,
                    AlbumName: item.AlbumName ?? string.Empty,
                    DurationMs: (int)Math.Round(item.Duration * 1000.0),
                    SyncedLyrics: item.SyncedLyrics,
                    PlainLyrics: item.PlainLyrics));
            }
            return hits;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RequestErrorLogger.Log("LRCLIB", "SearchAsync", query, ex);
            // 网络异常 / JSON 损坏 → 空列表，让上层做兜底
            return Array.Empty<LrcLibSearchHit>();
        }
    }

    /// <summary>
    /// 手动关键词搜索：把用户输入的原始关键词直接作为 <c>q=</c> 发到 /api/search。
    /// 与 <see cref="SearchAsync(string,string,string,CancellationToken)"/>（走曲目元数据
    /// 构造关键词）不同的入口：这里不拼 artist、不做 TrackNameKey 预过滤，
    /// 让用户完全控制搜索词。关键词为空或经 Normalize 后为空 → 空列表。
    /// </summary>
    public async Task<IReadOnlyList<LrcLibSearchHit>> SearchByKeywordAsync(
        string keyword,
        CancellationToken cancellationToken = default)
    {
        keyword = LyricsTextNormalizer.Normalize(keyword);
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return Array.Empty<LrcLibSearchHit>();
        }

        var query = $"search?q={Uri.EscapeDataString(keyword)}";

        try
        {
            using var response = await _httpClient.GetAsync(query, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Array.Empty<LrcLibSearchHit>();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var items = await JsonSerializer.DeserializeAsync<List<LrcLibSearchItem>>(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (items is null || items.Count == 0)
            {
                return Array.Empty<LrcLibSearchHit>();
            }

            var hits = new List<LrcLibSearchHit>(items.Count);
            foreach (var item in items)
            {
                if (item is null) continue;
                hits.Add(new LrcLibSearchHit(
                    Id: item.Id,
                    TrackName: item.TrackName ?? string.Empty,
                    ArtistName: item.ArtistName ?? string.Empty,
                    AlbumName: item.AlbumName ?? string.Empty,
                    DurationMs: (int)Math.Round(item.Duration * 1000.0),
                    SyncedLyrics: item.SyncedLyrics,
                    PlainLyrics: item.PlainLyrics));
            }
            return hits;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RequestErrorLogger.Log("LRCLIB", "SearchByKeywordAsync", query, ex);
            return Array.Empty<LrcLibSearchHit>();
        }
    }

    /// <summary>
    /// 构造与 lrclib.net 搜索框相近的关键词：取曲名主干，仅在艺人名含 CJK 时附加艺人。
    /// </summary>
    internal static string BuildSearchQuery(string trackName, string? artistName)
    {
        var core = TrackNameKey(trackName);
        if (core.Length == 0) return string.Empty;

        if (!string.IsNullOrWhiteSpace(artistName) && ContainsCjk(artistName))
        {
            return $"{core} {artistName.Trim()}";
        }

        return core;
    }

    /// <summary>
    /// 曲名比对键：去 " - " / 括号后缀，再由调用方保证已 t2s（或此处再 Normalize）。
    /// </summary>
    internal static string TrackNameKey(string? trackName)
    {
        var core = LyricsTextNormalizer.Normalize(trackName) ?? (trackName ?? string.Empty).Trim();
        if (core.Length == 0) return string.Empty;

        var dash = core.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
        {
            core = core[..dash].Trim();
        }

        var paren = core.IndexOfAny(['(', '（']);
        if (paren > 0)
        {
            core = core[..paren].Trim();
        }

        return core;
    }

    private static bool ContainsCjk(string value)
    {
        foreach (var ch in value)
        {
            if (ch is >= '\u3040' and <= '\u30FF' // Hiragana/Katakana
                or >= '\u3400' and <= '\u4DBF' // CJK Ext A
                or >= '\u4E00' and <= '\u9FFF' // CJK Unified
                or >= '\uF900' and <= '\uFAFF') // CJK Compatibility
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 探活：发一个轻量 GET 到 <c>/api/search?q=test</c>，2xx 即视为可达。
    /// 任何异常返回 false。
    /// </summary>
    public async Task<bool> ProbeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync("search?q=test", cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            RequestErrorLogger.Log("LRCLIB", "ProbeAsync", "", ex);
            return false;
        }
    }
}

/// <summary>
/// 单条搜索命中，供 <see cref="LyricsSearchService"/> 按 duration 距离排序时使用。
/// 内部类型：UI 不直接消费。
/// </summary>
internal sealed record LrcLibSearchHit(
    int Id,
    string TrackName,
    string ArtistName,
    string AlbumName,
    int DurationMs,
    string? SyncedLyrics,
    string? PlainLyrics);

/// <summary>
/// LRCLIB /api/search 数组元素的反序列化目标。字段名按官方 camelCase JSON 一一对应。
/// </summary>
internal sealed class LrcLibSearchItem
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("trackName")]
    public string? TrackName { get; set; }

    [JsonPropertyName("artistName")]
    public string? ArtistName { get; set; }

    [JsonPropertyName("albumName")]
    public string? AlbumName { get; set; }

    /// <summary>LRCLIB 返回的是秒（float），需 ×1000 转为毫秒。</summary>
    [JsonPropertyName("duration")]
    public double Duration { get; set; }

    [JsonPropertyName("syncedLyrics")]
    public string? SyncedLyrics { get; set; }

    [JsonPropertyName("plainLyrics")]
    public string? PlainLyrics { get; set; }
}

internal sealed class LrcLibLyricsResponse
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("syncedLyrics")]
    public string? SyncedLyrics { get; set; }

    [JsonPropertyName("plainLyrics")]
    public string? PlainLyrics { get; set; }
}