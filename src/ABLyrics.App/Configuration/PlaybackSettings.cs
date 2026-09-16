namespace ABLyrics.App.Configuration;

public sealed class PlaybackSettings
{
    /// <summary>播放来源；固定为 "SystemMedia"。旧值 "Spotify" 在 Load 时迁移。</summary>
    public string ActiveSource { get; set; } = "SystemMedia";

    /// <summary>是否启用 Spotify 元数据增强；默认开启。</summary>
    public bool SpotifyEnhanced { get; set; } = true;
}