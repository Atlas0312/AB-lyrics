using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services;
using ABLyrics.App.Services.Lyrics;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

public class PlaybackCoordinatorSnapshotChangedTests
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

        public event Action<PlaybackState?>? SnapshotChanged;
#pragma warning disable CS0067
        public event Action<string>? AuthenticationFailed;
#pragma warning restore CS0067

        public void RaiseSnapshot(PlaybackState? s) => SnapshotChanged?.Invoke(s);
    }

    private sealed class CountingLyricsService : ILyricsService
    {
        public int FetchCalls;
        public IReadOnlyList<string> AvailableSources => new[] { "LRCLIB" };
        public Task<LyricsCandidate?> FetchLyricsAsync(TrackInfo t, CancellationToken ct = default)
        { Interlocked.Increment(ref FetchCalls); return Task.FromResult<LyricsCandidate?>(null); }
        public Task<LyricsCandidate?> FetchFromSourceAsync(TrackInfo t, string s, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
        public Task<LyricsCandidate?> FetchCandidateAsync(TrackInfo t, CandidateOrigin o, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
    }

    private static PlaybackState State(string trackId, long pos = 1000, bool playing = true)
        => new()
        {
            Track = new TrackInfo { Id = trackId, Name = "N", Artist = "A", Album = "Al", DurationMs = 200000 },
            ProgressMs = pos,
            IsPlaying = playing,
            LastUpdatedAt = DateTimeOffset.UtcNow,
        };

    private static (PlaybackCoordinator coord, FakeSource src, CountingLyricsService lyrics) Build()
    {
        var registry = new PlaybackSourceRegistry();
        var src = new FakeSource();
        registry.Register(src);
        var lyrics = new CountingLyricsService();
        var coord = new PlaybackCoordinator(
            registry, "SystemMedia", lyrics,
            new LyricsBehaviorService(new LyricsBehaviorSettings()),
            new DisplaySettingsService(new DisplayStyleSettings()));
        return (coord, src, lyrics);
    }

    [Fact]
    public void SnapshotChanged_UpdatesTrackTitleImmediately()
    {
        var (coord, src, _) = Build();
        src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => coord.TrackTitle == "N", TimeSpan.FromSeconds(2));
        Assert.Equal("N", coord.TrackTitle);
    }

    [Fact]
    public void SnapshotChanged_SameTrackBurst_LoadsLyricsOnce()
    {
        var (coord, src, lyrics) = Build();
        for (var i = 0; i < 10; i++) src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => lyrics.FetchCalls > 0, TimeSpan.FromSeconds(2));
        Thread.Sleep(300);
        Assert.Equal(1, lyrics.FetchCalls);
    }

    [Fact]
    public void SnapshotChanged_SingleNull_DoesNotClearTitle()
    {
        // 首次 null：不清空 UI（避免瞬断闪屏）
        var (coord, src, _) = Build();
        src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => coord.TrackTitle == "N", TimeSpan.FromSeconds(2));

        src.RaiseSnapshot(null);
        Thread.Sleep(300);

        Assert.Equal("N", coord.TrackTitle);
    }

    [Fact]
    public void SnapshotChanged_TwoConsecutiveNulls_ClearsTitle()
    {
        // 连续两次 null：清空 UI 并报断开
        var (coord, src, _) = Build();
        src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => coord.TrackTitle == "N", TimeSpan.FromSeconds(2));

        src.RaiseSnapshot(null);
        Thread.Sleep(150);
        src.RaiseSnapshot(null);

        SpinWait.SpinUntil(() => string.IsNullOrEmpty(coord.TrackTitle), TimeSpan.FromSeconds(2));
        Assert.Empty(coord.TrackTitle);
    }

    [Fact]
    public void SnapshotChanged_NullThenNonNull_DoesNotClear()
    {
        // null 后又恢复正常：不应清空（瞬断恢复）
        var (coord, src, _) = Build();
        src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => coord.TrackTitle == "N", TimeSpan.FromSeconds(2));

        src.RaiseSnapshot(null);
        src.RaiseSnapshot(State("t1"));

        Thread.Sleep(300);
        Assert.Equal("N", coord.TrackTitle);
    }

    [Fact]
    public void TwoConsecutiveNulls_ReportsDisconnected()
    {
        var (coord, src, _) = Build();
        src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => coord.TrackTitle == "N", TimeSpan.FromSeconds(2));

        src.RaiseSnapshot(null);
        Thread.Sleep(150);
        src.RaiseSnapshot(null);

        SpinWait.SpinUntil(
            () => coord.StatusText.Contains("断开"),
            TimeSpan.FromSeconds(2));
        Assert.Contains("断开", coord.StatusText);
    }

    [Fact]
    public void PollInterval_IsOneSecond()
    {
        var (coord, _, _) = Build();
        Assert.Equal(1000, PlaybackCoordinator.PollIntervalMsForTest);
    }

    [Fact]
    public void Dispose_DoesNotThrow()
    {
        var (coord, _, _) = Build();
        coord.Dispose();
    }
}
