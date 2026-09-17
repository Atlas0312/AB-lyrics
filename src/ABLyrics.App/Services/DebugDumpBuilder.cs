using ABLyrics.App.Models;
using Lyricify.Lyrics.Parsers;

namespace ABLyrics.App.Services;

/// <summary>
/// 调试转储所需的全部输入快照（纯数据，无行为）。
/// 由 <see cref="PlaybackCoordinator.TryBuildLyricsDebugDump"/> 从当前实例状态组装后传入，
/// 使 <see cref="DebugDumpBuilder"/> 保持纯函数（可单测、无实例依赖）。
/// </summary>
public sealed record DebugDumpData
{
    public required LyricsCandidate Candidate { get; init; }
    public required string TrackTitle { get; init; }
    public required string TrackArtist { get; init; }
    public required string TrackAlbum { get; init; }
    public required string? LoadedTrackId { get; init; }

    /// <summary>Spotify 真实曲目 ID（增强器提供，可能为空）。PlaybackLink 用它拼。</summary>
    public string? SpotifyId { get; init; }
    public required int TrackDurationMs { get; init; }
    public required long InterpolatedProgressMs { get; init; }
    public required long SampleAgeMs { get; init; }
    public required bool IsPlaying { get; init; }
    public required int SyncOffsetMs { get; init; }
    public required long LastPollProgressMs { get; init; }
    public required string PreviousLine { get; init; }
    public required string CurrentLine { get; init; }
    public required string NextLine { get; init; }
    public required string LyricsSource { get; init; }
}

/// <summary>
/// 调试转储构建器：把"同步排查用快照"格式化为纯文本的静态纯函数集合。
/// 无状态、无外部 IO，输入完全由 <see cref="DebugDumpData"/> 提供，便于单元测试与回归。
/// </summary>
public static class DebugDumpBuilder
{
    /// <summary>构建完整调试转储。无歌词时返回 null。</summary>
    public static string? TryBuild(DebugDumpData data)
    {
        var candidate = data.Candidate;
        var rawText = candidate?.SyncedLyrics ?? candidate?.PlainLyrics;
        if (candidate is null || string.IsNullOrWhiteSpace(rawText))
        {
            return null;
        }

        var sb = new System.Text.StringBuilder(rawText.Length + 2048);
        var interpolated = data.InterpolatedProgressMs;

        sb.AppendLine("=== ABLyrics Lyrics Sync Debug Dump ===");
        sb.AppendLine($"ExportedAt: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}");
        sb.AppendLine();

        sb.AppendLine("--- Track ---");
        sb.AppendLine($"Title: {data.TrackTitle}");
        sb.AppendLine($"Artist: {data.TrackArtist}");
        sb.AppendLine($"Album: {data.TrackAlbum}");
        sb.AppendLine($"TrackId: {data.LoadedTrackId ?? "(null)"}");
        sb.AppendLine($"DurationMs: {data.TrackDurationMs} ({FormatClock(data.TrackDurationMs)})");
        // 只有真实 Spotify ID 才能拼出可用链接；合成 ID（spotify.exe|歌名|艺人）拼出来是废的。
        if (!string.IsNullOrWhiteSpace(data.SpotifyId))
        {
            sb.AppendLine($"PlaybackLink: https://open.spotify.com/track/{data.SpotifyId}");
        }

        sb.AppendLine();
        sb.AppendLine("--- Sync State (why may be off) ---");
        sb.AppendLine($"IsPlaying: {data.IsPlaying}");
        sb.AppendLine($"SyncOffsetMs: {data.SyncOffsetMs}");
        sb.AppendLine($"LastPollProgressMs: {data.LastPollProgressMs} ({FormatClock(data.LastPollProgressMs)})");
        sb.AppendLine($"SampleAgeMs: {data.SampleAgeMs}");
        sb.AppendLine($"InterpolatedProgressMs (= poll + clamp(age) - SyncOffset): {interpolated} ({FormatClock(interpolated)})");
        sb.AppendLine($"DisplayedPrevious: {data.PreviousLine}");
        sb.AppendLine($"DisplayedCurrent: {data.CurrentLine}");
        sb.AppendLine($"DisplayedNext: {data.NextLine}");

        sb.AppendLine();
        sb.AppendLine("--- Lyrics Source ---");
        sb.AppendLine($"UiLyricsSource: {data.LyricsSource}");
        sb.AppendLine($"CandidateSource: {candidate.Source}");
        sb.AppendLine($"CandidateLabel: {candidate.Label}");
        sb.AppendLine($"CandidateDurationMs: {candidate.DurationMs}");
        sb.AppendLine($"HasSyncedLyrics: {!string.IsNullOrWhiteSpace(candidate.SyncedLyrics)}");
        sb.AppendLine($"HasPlainLyrics: {!string.IsNullOrWhiteSpace(candidate.PlainLyrics)}");
        AppendOriginDebug(sb, candidate.Origin, data.TrackTitle, data.TrackArtist);

        if (!string.IsNullOrWhiteSpace(candidate.SyncedLyrics))
        {
            var data_parsed = LrcParser.Parse(candidate.SyncedLyrics);
            sb.AppendLine();
            sb.AppendLine("--- Parsed Timeline (engine input) ---");
            sb.AppendLine("# index\tstartMs\tlrcTag\ttext");
            if (data_parsed?.Lines is { Count: > 0 } lines)
            {
                var activeIndex = -1;
                for (var i = 0; i < lines.Count; i++)
                {
                    var start = lines[i].StartTime ?? 0;
                    if (start <= interpolated)
                    {
                        activeIndex = i;
                    }

                    var tag = FormatLrcTag(start);
                    var text = (lines[i].Text ?? string.Empty).Replace('\t', ' ');
                    var marker = i == activeIndex ? " <== current @ interpolated" : string.Empty;
                    sb.AppendLine($"{i}\t{start}\t{tag}\t{text}{marker}");
                }

                if (activeIndex < 0 && lines.Count > 0)
                {
                    sb.AppendLine($"# note: interpolated ({interpolated}ms) is before first line ({lines[0].StartTime ?? 0}ms)");
                }
            }
            else
            {
                sb.AppendLine("# (parser produced no timed lines)");
            }

            sb.AppendLine();
            sb.AppendLine("--- Synced Lyrics (raw) ---");
            sb.AppendLine(candidate.SyncedLyrics.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(candidate.PlainLyrics))
        {
            sb.AppendLine();
            sb.AppendLine("--- Plain Lyrics (raw) ---");
            sb.AppendLine(candidate.PlainLyrics.TrimEnd());
        }

        sb.AppendLine();
        sb.AppendLine("=== End ===");
        return sb.ToString();
    }

    /// <summary>追加来源信息块。纯函数：仅操作传入的 StringBuilder 与参数。</summary>
    public static void AppendOriginDebug(
        System.Text.StringBuilder sb,
        CandidateOrigin origin,
        string title,
        string artist)
    {
        switch (origin)
        {
            case CandidateOrigin.Local local:
                sb.AppendLine("OriginKind: Local");
                sb.AppendLine($"OriginFilePath: {local.FilePath}");
                sb.AppendLine($"OriginLink: file:///{local.FilePath.Replace('\\', '/')}");
                break;
            case CandidateOrigin.Lrclib lrclib:
                sb.AppendLine("OriginKind: LRCLIB");
                sb.AppendLine($"OriginId: {lrclib.LrclibId}");
                sb.AppendLine($"OriginApiLink: https://lrclib.net/api/get/{lrclib.LrclibId}");
                var lrclibQuery = string.Join(' ', new[] { artist, title }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(lrclibQuery))
                {
                    sb.AppendLine($"OriginSearchLink: https://lrclib.net/?q={Uri.EscapeDataString(lrclibQuery)}");
                }
                break;
            case CandidateOrigin.Netease netease:
                sb.AppendLine("OriginKind: Netease");
                sb.AppendLine($"OriginId: {netease.NeteaseSongId}");
                sb.AppendLine($"OriginLink: https://music.163.com/#/song?id={netease.NeteaseSongId}");
                break;
            default:
                sb.AppendLine($"OriginKind: {origin.GetType().Name}");
                sb.AppendLine($"Origin: {origin}");
                break;
        }
    }

    /// <summary>格式化毫秒为 m:ss.fff 时钟文本。</summary>
    public static string FormatClock(long ms)
    {
        if (ms < 0) ms = 0;
        var totalSeconds = ms / 1000.0;
        var m = (int)(totalSeconds / 60);
        var s = totalSeconds - m * 60;
        return $"{m:00}:{s:00.000}";
    }

    /// <summary>格式化毫秒为 [mm:ss.cc] LRC 时间标签。</summary>
    public static string FormatLrcTag(int ms)
    {
        if (ms < 0) ms = 0;
        var m = ms / 60000;
        var s = (ms % 60000) / 1000;
        var cs = (ms % 1000) / 10;
        return $"[{m:00}:{s:00}.{cs:00}]";
    }
}
