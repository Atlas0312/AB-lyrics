namespace ABLyrics.App.Models;

public sealed class PlaybackState
{
    public required TrackInfo Track { get; init; }
    public long ProgressMs { get; init; }
    public bool IsPlaying { get; init; }

    /// <summary>SMTC 数据的采集时刻（推算进度起算点）。非 SMTC 来源可不设置。</summary>
    public DateTimeOffset LastUpdatedAt { get; init; }
}
