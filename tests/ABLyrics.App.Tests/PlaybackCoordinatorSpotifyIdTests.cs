using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services;
using ABLyrics.App.Services.Lyrics;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>
/// 回归：协调器必须把增强器提供的 <see cref="TrackInfo.SpotifyId"/> 接住并暴露。
/// 曾经丢弃它 → 「双击打开 Spotify」与调试 dump 的 PlaybackLink 都用合成 ID
/// （spotify.exe|歌名|艺人）拼 URI → 废链接，只能唤起 Spotify 主窗口。
/// </summary>
public class PlaybackCoordinatorSpotifyIdTests
{
    private sealed class FakeSource : IPlaybackSource
    {
        public string Id => "SystemMedia";
        public string DisplayName => "System Media";
        public bool IsAvailable => true;
        public bool IsConnected { get; private set; } = true;
        public PlaybackState? Next { get; set; }

        public Task<bool> TryRestoreSessionAsync(CancellationToken ct = default)
        { IsConnected = true; return Task.FromResult(true); }
        public Task ConnectAsync(CancellationToken ct = default)
        { IsConnected = true; return Task.CompletedTask; }
        public void Disconnect() => IsConnected = false;
        public Task<PlaybackState?> GetSnapshotAsync(CancellationToken ct = default)
            => Task.FromResult(Next);

#pragma warning disable CS0067
        public event Action<PlaybackState?>? SnapshotChanged;
        public event Action<string>? AuthenticationFailed;
#pragma warning restore CS0067
    }

    private sealed class NullLyricsService : ILyricsService
    {
        public IReadOnlyList<string> AvailableSources => new[] { "LRCLIB" };
        public Task<LyricsCandidate?> FetchLyricsAsync(TrackInfo t, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
        public Task<LyricsCandidate?> FetchFromSourceAsync(TrackInfo t, string s, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
        public Task<LyricsCandidate?> FetchCandidateAsync(TrackInfo t, CandidateOrigin o, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
    }

    private static TrackInfo Track(string id, string? spotifyId = null) =>
        new() { Id = id, Name = "Song", Artist = "Artist", Album = "Album", DurationMs = 200000, SpotifyId = spotifyId };

    private static PlaybackState State(TrackInfo t, bool playing = true) =>
        new() { Track = t, ProgressMs = 1000, IsPlaying = playing, LastUpdatedAt = DateTimeOffset.UtcNow };

    private static (PlaybackCoordinator coord, FakeSource src) Build()
    {
        var registry = new PlaybackSourceRegistry();
        var src = new FakeSource();
        registry.Register(src);
        var coord = new PlaybackCoordinator(
            registry, "SystemMedia", new NullLyricsService(),
            new LyricsBehaviorService(new LyricsBehaviorSettings()),
            new DisplaySettingsService(new DisplayStyleSettings()));
        return (coord, src);
    }

    private static async Task ApplyAsync(PlaybackCoordinator c, PlaybackState? s)
    {
        var m = typeof(PlaybackCoordinator).GetMethod(
            "ApplySnapshotAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        await (Task)m.Invoke(c, new object?[] { s, CancellationToken.None })!;
    }

    [Fact]
    public async Task EnrichedSnapshot_ExposesSpotifyId()
    {
        var (coord, _) = Build();
        await ApplyAsync(coord, State(Track("sm|song|artist", spotifyId: "1LdXpFzKjF7Jz6jA82DYs0")));

        Assert.Equal("1LdXpFzKjF7Jz6jA82DYs0", coord.GetCurrentSpotifyId());
        // 合成 ID 仍然独立保留（换歌检测用）
        Assert.Equal("sm|song|artist", coord.GetCurrentTrackId());
    }

    [Fact]
    public async Task NoEnrichment_SpotifyIdIsNull_TrackIdStillSet()
    {
        var (coord, _) = Build();
        await ApplyAsync(coord, State(Track("sm|song|artist")));

        Assert.Null(coord.GetCurrentSpotifyId());
        Assert.Equal("sm|song|artist", coord.GetCurrentTrackId());
    }

    /// <summary>
    /// 增强可能晚到：首帧 null（miss/超时），后续帧才有真实 ID。
    /// 若只在换歌时赋值就会永久丢失 → 必须每帧刷新。
    /// </summary>
    [Fact]
    public async Task EnrichmentArrivesLate_SpotifyIdGetsFilledOnLaterSnapshot()
    {
        var (coord, _) = Build();
        var id = "sm|song|artist";

        await ApplyAsync(coord, State(Track(id, spotifyId: null)));
        Assert.Null(coord.GetCurrentSpotifyId());

        // 同一首歌的后续快照带上了增强结果
        await ApplyAsync(coord, State(Track(id, spotifyId: "3XF5xLJHOQQRbWya6hBp7d")));
        Assert.Equal("3XF5xLJHOQQRbWya6hBp7d", coord.GetCurrentSpotifyId());
    }

    [Fact]
    public async Task TrackSwitch_ClearsStaleSpotifyId()
    {
        var (coord, _) = Build();
        await ApplyAsync(coord, State(Track("sm|a|artist", spotifyId: "OLDID")));
        Assert.Equal("OLDID", coord.GetCurrentSpotifyId());

        await ApplyAsync(coord, State(Track("sm|b|artist", spotifyId: null)));
        Assert.Null(coord.GetCurrentSpotifyId());
    }
}
