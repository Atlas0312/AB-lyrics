using ABLyrics.App.Models;
using ABLyrics.App.Services.Spotify;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// 用 Spotify Web API 增强 SMTC 元数据。
/// 四个条件全满足才调用：开关开 + 已登录 + AUMID 含 Spotify + 曲名一致。
/// 失败静默返回 null，由调用方回退 SMTC 元数据。
/// </summary>
/// <remarks>
/// 增强结果只补充元数据（ISRC 等）与 Spotify 真实 ID；
/// <see cref="TrackInfo.Id"/> 始终沿用 SMTC 合成 ID，保证换歌检测稳定
/// （增强结果时有时无不应被误判为换歌）。
/// </remarks>
internal sealed class SpotifyTrackMetadataEnricher : ISpotifyTrackMetadataEnricher
{
    public const int CacheTtlMs = 5000;
    public static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(2);

    private readonly ISpotifyPlaybackService _playback;
    private readonly ISpotifyAuthService _auth;
    private readonly Func<bool> _isEnhancedEnabled;
    private readonly SpotifyEnrichmentCache _cache;

    public SpotifyTrackMetadataEnricher(
        ISpotifyPlaybackService playback,
        ISpotifyAuthService auth,
        Func<bool> isEnhancedEnabled,
        SpotifyEnrichmentCache cache)
    {
        _playback = playback;
        _auth = auth;
        _isEnhancedEnabled = isEnhancedEnabled;
        _cache = cache;
    }

    public async Task<TrackInfo?> TryEnrichAsync(
        TrackInfo smtcTrack, string sourceAppId, CancellationToken cancellationToken)
    {
        // 条件 1：开关
        if (!_isEnhancedEnabled()) return null;
        // 条件 2：已登录
        if (!_auth.IsAuthenticated) return null;
        // 条件 3：来源是 Spotify
        if (sourceAppId is null ||
            !sourceAppId.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var cacheKey = SmtcTrackKey.Compose(sourceAppId, smtcTrack.Name, smtcTrack.Artist);
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGet(cacheKey, now, CacheTtlMs, out var cached))
        {
            return cached;
        }

        TrackInfo? result = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(ApiTimeout);

            var spotify = await _playback.GetCurrentPlaybackAsync(cts.Token).ConfigureAwait(false);

            // 条件 4：曲名一致
            if (spotify is not null &&
                string.Equals(
                    SmtcTrackKey.Normalize(spotify.Track.Name),
                    SmtcTrackKey.Normalize(smtcTrack.Name),
                    StringComparison.Ordinal))
            {
                result = new TrackInfo
                {
                    Id = smtcTrack.Id,               // Id 保持稳定：沿用 SMTC 合成 ID
                    SpotifyId = spotify.Track.Id,    // 真实 ID 放独立字段
                    Name = smtcTrack.Name,           // 其余字段保留 SMTC
                    Artist = smtcTrack.Artist,
                    Album = smtcTrack.Album,
                    DurationMs = smtcTrack.DurationMs,
                    Isrc = spotify.Track.Isrc,
                };
            }
        }
        catch
        {
            result = null;   // 超时/异常/认证失败一律静默
        }

        // 成败都缓存（含 null）
        _cache.Set(cacheKey, result, DateTimeOffset.UtcNow);
        return result;
    }
}
