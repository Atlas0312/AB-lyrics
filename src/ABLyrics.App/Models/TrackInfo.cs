namespace ABLyrics.App.Models;

public sealed class TrackInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Artist { get; init; }
    public string Album { get; init; } = string.Empty;
    public int DurationMs { get; init; }
    public string? Isrc { get; init; }

    /// <summary>
    /// Spotify 真实曲目 ID（增强器提供）。仅作元数据标记，不参与换歌检测。
    /// <see cref="Id"/> 始终是稳定的来源合成 ID。
    /// </summary>
    public string? SpotifyId { get; init; }
}
