using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// Spotify 元数据增强器。用 Spotify Web API 补全 SMTC 拿不到的 TrackId / Isrc。
/// 契约：失败一律返回 null（调用方回退 SMTC 元数据），绝不抛异常给调用方。
/// </summary>
internal interface ISpotifyTrackMetadataEnricher
{
    /// <summary>
    /// 尝试增强。
    /// </summary>
    /// <param name="smtcTrack">SMTC 读到的曲目信息。</param>
    /// <param name="sourceAppId">来源应用 AUMID。</param>
    /// <returns>增强后的 TrackInfo；无法增强时返回 null。</returns>
    Task<TrackInfo?> TryEnrichAsync(TrackInfo smtcTrack, string sourceAppId, CancellationToken cancellationToken);
}
