using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services;
using ABLyrics.App.Services.Lyrics;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>
/// 切歌时不得出现「旧歌歌词残留影响布局」的中间态。
/// 根因（真机日志确证）：LoadTrackAsync 曾把「清引擎」与「重置布局/清显示字段」
/// 分成两个临界区，UI 插值线程（16ms）在中间读到旧歌词 → IsLyricsActive=true
/// 把刚置的居中顶掉 → 50ms 级闪烁（肉眼可见）。
/// 本测试用 PropertyChanged 回调重入 TickInterpolation，确定性模拟 UI 插值线程
/// 在「清显示字段」与「清引擎」之间插入的时序。
/// </summary>
public class PlaybackCoordinatorTrackSwitchTests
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

    /// <summary>返回带同步歌词的假服务，便于让引擎真的装入歌词。</summary>
    private sealed class FakeLyricsService : ILyricsService
    {
        public string? SyncedForTrackA { get; set; }
        public string? SyncedForTrackB { get; set; }

        public IReadOnlyList<string> AvailableSources => new[] { "LRCLIB" };

        public Task<LyricsCandidate?> FetchLyricsAsync(TrackInfo t, CancellationToken ct = default)
            => Task.FromResult(Candidate(t));

        public Task<LyricsCandidate?> FetchFromSourceAsync(TrackInfo t, string s, CancellationToken ct = default)
            => Task.FromResult(Candidate(t));

        public Task<LyricsCandidate?> FetchCandidateAsync(TrackInfo t, CandidateOrigin o, CancellationToken ct = default)
            => Task.FromResult(Candidate(t));

        private LyricsCandidate? Candidate(TrackInfo t)
        {
            var synced = t.Id.Contains("trackA") ? SyncedForTrackA : SyncedForTrackB;
            if (synced is null) return null;
            return new LyricsCandidate
            {
                Source = "LRCLIB",
                Label = "test",
                SyncedLyrics = synced,
                Origin = new CandidateOrigin.Lrclib(1),
                DurationMs = 200000,
            };
        }
    }

    private static TrackInfo Track(string id, string name) =>
        new() { Id = id, Name = name, Artist = "A", Album = "Al", DurationMs = 200000 };

    private static PlaybackState State(string id, string name, long pos, bool playing = true)
        => new()
        {
            Track = Track(id, name),
            ProgressMs = pos,
            IsPlaying = playing,
            LastUpdatedAt = DateTimeOffset.UtcNow,
        };

    private static (PlaybackCoordinator coord, FakeSource src) Build(ILyricsService lyrics)
    {
        var registry = new PlaybackSourceRegistry();
        var src = new FakeSource();
        registry.Register(src);
        var coord = new PlaybackCoordinator(
            registry, "SystemMedia", lyrics,
            new LyricsBehaviorService(new LyricsBehaviorSettings()),
            new DisplaySettingsService(new DisplayStyleSettings()));
        return (coord, src);
    }

    private static Task InvokeLoadTrackAsync(PlaybackCoordinator c, TrackInfo t)
    {
        var m = typeof(PlaybackCoordinator).GetMethod(
            "LoadTrackAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return (Task)m.Invoke(c, new object[] { t })!;
    }

    private static void Tick(PlaybackCoordinator c) => c.TickInterpolation();

    [Fact]
    public async Task SwitchTrack_DoesNotShowOldLyricsFrame()
    {
        // 歌 A 有歌词；切到歌 B（B 的歌词暂不可用）
        var lyrics = new FakeLyricsService
        {
            SyncedForTrackA = "[00:00.00]A-line-1\n[00:30.00]A-line-2\n",
            SyncedForTrackB = null,
        };
        var (coord, _) = Build(lyrics);

        await InvokeLoadTrackAsync(coord, Track("trackA", "SongA"));
        Tick(coord);
        Assert.Equal("A-line-1", coord.CurrentLine); // 前提：A 的歌词帧已生效

        // 模拟 UI 插值线程的插入点：显示字段被清空的瞬间立刻 tick 一次，
        // 并在插入点处拍下「此刻 UI 看到的帧」。旧实现里此刻引擎尚未清空，
        // tick 会把旧歌 A 的歌词读回来并顶掉居中 —— 这就是肉眼可见的闪烁；
        // 修复后引擎与布局同锁原子清空，插入点的 tick 读不到任何旧歌词。
        var snapshots = new List<(bool Center, string Line, bool Active)>();
        coord.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackCoordinator.CurrentLine)
                && coord.CurrentLine.Length == 0)
            {
                Tick(coord);
                snapshots.Add((coord.ShouldCenterTrackInfo, coord.CurrentLine, coord.IsLyricsActive));
            }
        };

        // 切换到 B：LoadTrackAsync 内部应原子清空引擎与布局
        await InvokeLoadTrackAsync(coord, Track("trackB", "SongB"));

        Assert.NotEmpty(snapshots);

        // 插入点（= UI 插值线程可能插进来的瞬间）绝不允许看到旧歌歌词，也不允许顶掉居中。
        foreach (var s in snapshots)
        {
            Assert.NotEqual("A-line-1", s.Line);
            Assert.NotEqual("A-line-2", s.Line);
            Assert.False(s.Active, $"插入点不得激活歌词（读到旧帧）: line='{s.Line}'");
            Assert.True(s.Center,
                $"切歌中间态必须保持居中，实际被顶掉（旧歌歌词残留）: line='{s.Line}'");
        }

        // 切歌后立刻 tick —— 最终态同样不得残留 A 的歌词
        Tick(coord);

        Assert.NotEqual("A-line-1", coord.CurrentLine);
        Assert.NotEqual("A-line-2", coord.CurrentLine);
        Assert.True(coord.ShouldCenterTrackInfo,
            "切歌后新歌歌词就位前必须保持居中（曲名居中显示）");
    }

    [Fact]
    public async Task SwitchTrack_TitleUpdatesToNewTrack()
    {
        var lyrics = new FakeLyricsService { SyncedForTrackA = "[00:00.00]A\n", SyncedForTrackB = null };
        var (coord, _) = Build(lyrics);

        await InvokeLoadTrackAsync(coord, Track("trackA", "SongA"));
        await InvokeLoadTrackAsync(coord, Track("trackB", "SongB"));
        Tick(coord);

        Assert.Equal("SongB", coord.TrackTitle);
    }
}
