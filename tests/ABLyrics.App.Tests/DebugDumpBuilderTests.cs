using ABLyrics.App.Models;
using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

public class DebugDumpBuilderTests
{
    private static DebugDumpData Dump(LyricsCandidate candidate, long interpolated = 9000) => new()
    {
        Candidate = candidate,
        TrackTitle = "Test Title",
        TrackArtist = "Test Artist",
        TrackAlbum = "Test Album",
        LoadedTrackId = "spotify:track:abc123",
        TrackDurationMs = 210_000,
        InterpolatedProgressMs = interpolated,
        SampleAgeMs = 42,
        IsPlaying = true,
        SyncOffsetMs = 150,
        LastPollProgressMs = 8000,
        PreviousLine = "prev",
        CurrentLine = "current",
        NextLine = "next",
        LyricsSource = "LRCLIB",
    };

    private static LyricsCandidate Candidate(
        string? synced = null,
        string? plain = null,
        CandidateOrigin? origin = null,
        string source = "LRCLIB") => new()
    {
        Source = source,
        Label = "label",
        SyncedLyrics = synced,
        PlainLyrics = plain,
        DurationMs = 210_000,
        Origin = origin ?? new CandidateOrigin.Lrclib(12345),
    };

    [Fact]
    public void NullCandidate_ReturnsNull()
    {
        Assert.Null(DebugDumpBuilder.TryBuild(Dump(null!)));
    }

    [Fact]
    public void EmptyLyrics_ReturnsNull()
    {
        var c = Candidate(synced: "   ", plain: "");
        Assert.Null(DebugDumpBuilder.TryBuild(Dump(c)));
    }

    [Fact]
    public void SyncedLyrics_BuildsDumpWithHeadersAndRawLyrics()
    {
        var c = Candidate(synced: "[00:01.00]Hello\n[00:03.00]World");
        var dump = DebugDumpBuilder.TryBuild(Dump(c, interpolated: 2000));

        Assert.NotNull(dump);
        Assert.Contains("=== ABLyrics Lyrics Sync Debug Dump ===", dump!);
        Assert.Contains("Test Title", dump);
        Assert.Contains("DurationMs: 210000", dump);
        Assert.Contains("IsPlaying: True", dump);
        Assert.Contains("--- Parsed Timeline (engine input) ---", dump);
        Assert.Contains("[00:01.00]\tHello", dump);
        Assert.Contains("--- Synced Lyrics (raw) ---", dump);
        Assert.Contains("[00:01.00]Hello", dump);
        Assert.Contains("=== End ===", dump);
    }

    [Fact]
    public void PlainLyrics_BuildsDumpWithPlainSection()
    {
        var c = Candidate(plain: "line one\nline two");
        var dump = DebugDumpBuilder.TryBuild(Dump(c));

        Assert.NotNull(dump);
        Assert.DoesNotContain("--- Parsed Timeline (engine input) ---", dump!);
        Assert.Contains("--- Plain Lyrics (raw) ---", dump);
        Assert.Contains("line one", dump);
    }

    [Fact]
    public void AppendOriginDebug_Local_EmitsLocalLinks()
    {
        var sb = new System.Text.StringBuilder();
        DebugDumpBuilder.AppendOriginDebug(sb, new CandidateOrigin.Local(@"C:\foo\bar.lrc"), "t", "a");

        var s = sb.ToString();
        Assert.Contains("OriginKind: Local", s);
        Assert.Contains(@"OriginFilePath: C:\foo\bar.lrc", s);
        Assert.Contains("OriginLink: file:///C:/foo/bar.lrc", s);
    }

    [Fact]
    public void AppendOriginDebug_Lrclib_EmitsApiLinkAndSearchLink()
    {
        var sb = new System.Text.StringBuilder();
        DebugDumpBuilder.AppendOriginDebug(sb, new CandidateOrigin.Lrclib(54321), "My Title", "My Artist");

        var s = sb.ToString();
        Assert.Contains("OriginKind: LRCLIB", s);
        Assert.Contains("OriginId: 54321", s);
        Assert.Contains("https://lrclib.net/api/get/54321", s);
        Assert.Contains("https://lrclib.net/?q=My%20Artist%20My%20Title", s);
    }

    [Fact]
    public void AppendOriginDebug_Netease_EmitsSongLink()
    {
        var sb = new System.Text.StringBuilder();
        DebugDumpBuilder.AppendOriginDebug(sb, new CandidateOrigin.Netease(987654), "t", "a");

        var s = sb.ToString();
        Assert.Contains("OriginKind: Netease", s);
        Assert.Contains("OriginId: 987654", s);
        Assert.Contains("https://music.163.com/#/song?id=987654", s);
    }

    [Fact]
    public void FormatClock_FormatsMinutesSeconds()
    {
        Assert.Equal("03:30.000", DebugDumpBuilder.FormatClock(210_000));
    }

    [Fact]
    public void FormatLrcTag_FormatsMinutesSecondsCentis()
    {
        Assert.Equal("[03:30.00]", DebugDumpBuilder.FormatLrcTag(210_000));
    }
}
