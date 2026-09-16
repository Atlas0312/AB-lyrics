namespace ABLyrics.App.Services.Playback;

/// <summary>
/// SMTC 会话的一次读取结果。
/// </summary>
public sealed record SystemMediaSessionSnapshot(
    /// <summary>播放位置（毫秒），来自 TimelineProperties.Position。</summary>
    long PositionMs,
    /// <summary>总时长（毫秒），来自 TimelineProperties.EndTime。</summary>
    int DurationMs,
    /// <summary>是否正在播放。</summary>
    bool IsPlaying,
    /// <summary>SMTC 数据的采集时刻（推算起算点，关键）。</summary>
    DateTimeOffset LastUpdatedAt,
    string? ArtistName,
    string? TrackTitle,
    string? AlbumTitle,
    /// <summary>来源应用的 AUMID。</summary>
    string AppId)
{
    /// <summary>无可用曲目时的空快照。</summary>
    public static SystemMediaSessionSnapshot Empty { get; } =
        new(0, 0, false, DateTimeOffset.MinValue, null, null, null, "");

    /// <summary>曲名为空视为无可用曲目。</summary>
    public bool HasTrack => !string.IsNullOrWhiteSpace(TrackTitle);
}
