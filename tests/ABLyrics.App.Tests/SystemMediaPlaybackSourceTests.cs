using System.Net.Http;
using ABLyrics.App.Models;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>可控的 SMTC 读取器替身。</summary>
internal sealed class FakeSystemMediaSessionReader : ISystemMediaSessionReader
{
    public int StartWatchingCalls { get; private set; }
    public int StopWatchingCalls { get; private set; }
    public SystemMediaSessionSnapshot Current { get; set; } = SystemMediaSessionSnapshot.Empty;

    public Task<SystemMediaSessionSnapshot> ReadCurrentSessionAsync(CancellationToken ct = default)
        => Task.FromResult(Current);

    public void StartWatching() => StartWatchingCalls++;
    public void StopWatching() => StopWatchingCalls++;

    public event EventHandler<SystemMediaSessionSnapshot>? SessionChanged;

    public void RaiseSessionChanged(SystemMediaSessionSnapshot snap)
    {
        Current = snap;
        SessionChanged?.Invoke(this, snap);
    }
}

public class SystemMediaPlaybackSourceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 10, 0, 0, TimeSpan.Zero);

    private static SystemMediaSessionSnapshot Snap(
        string title = "Song", string artist = "Artist", long pos = 1000,
        bool playing = true, string appId = "Spotify.exe", int dur = 200000,
        DateTimeOffset? updated = null)
        => new(pos, dur, playing, updated ?? T0, artist, title, "Album", appId);

    [Fact]
    public void Id_And_DisplayName()
    {
        var src = new SystemMediaPlaybackSource(new FakeSystemMediaSessionReader());
        Assert.Equal("SystemMedia", src.Id);
        Assert.Equal("System Media", src.DisplayName);
        Assert.True(src.IsAvailable);
    }

    [Fact]
    public async Task GetSnapshot_WithTrack_ReturnsState()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var src = new SystemMediaPlaybackSource(reader);

        var state = await src.GetSnapshotAsync();

        Assert.NotNull(state);
        Assert.Equal("Song", state!.Track.Name);
        Assert.Equal("Artist", state.Track.Artist);
        Assert.True(state.IsPlaying);
    }

    [Fact]
    public async Task GetSnapshot_NoTrack_ReturnsNull()
    {
        var reader = new FakeSystemMediaSessionReader
        {
            Current = new SystemMediaSessionSnapshot(0, 0, false, T0, null, null, null, "Spotify.exe")
        };
        Assert.Null(await new SystemMediaPlaybackSource(reader).GetSnapshotAsync());
    }

    [Fact]
    public async Task GetSnapshot_TrackId_IsComposedFromAppTitleArtist()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var state = await new SystemMediaPlaybackSource(reader).GetSnapshotAsync();
        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }

    [Fact]
    public async Task GetSnapshot_DifferentAppId_DifferentTrackId()
    {
        var r1 = new FakeSystemMediaSessionReader { Current = Snap(appId: "Spotify.exe") };
        var r2 = new FakeSystemMediaSessionReader { Current = Snap(appId: "QQMusic.exe") };

        var s1 = await new SystemMediaPlaybackSource(r1).GetSnapshotAsync();
        var s2 = await new SystemMediaPlaybackSource(r2).GetSnapshotAsync();

        Assert.NotEqual(s1!.Track.Id, s2!.Track.Id);
    }

    [Fact]
    public async Task GetSnapshot_PropagatesLastUpdatedAt()
    {
        // 关键：推算起算点必须原样传给上层
        var updated = T0.AddSeconds(-1);
        var reader = new FakeSystemMediaSessionReader { Current = Snap(updated: updated) };
        var state = await new SystemMediaPlaybackSource(reader).GetSnapshotAsync();

        Assert.Equal(updated, state!.LastUpdatedAt);
        Assert.Equal(1000, state.ProgressMs);
    }

    [Fact]
    public async Task Connect_StartsWatching_AndMarksConnected()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);

        await src.ConnectAsync();

        Assert.True(src.IsConnected);
        Assert.Equal(1, reader.StartWatchingCalls);
    }

    [Fact]
    public async Task TryRestore_StartsWatching_AndMarksConnected()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);

        Assert.True(await src.TryRestoreSessionAsync());
        Assert.True(src.IsConnected);
        Assert.Equal(1, reader.StartWatchingCalls);
    }

    [Fact]
    public async Task ConnectTwice_DoesNotDoubleSubscribe()   // 幂等
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);

        await src.ConnectAsync();
        await src.ConnectAsync();

        Assert.Equal(1, reader.StartWatchingCalls);
    }

    [Fact]
    public void Disconnect_StopsWatching()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);
        src.ConnectAsync().GetAwaiter().GetResult();

        src.Disconnect();

        Assert.False(src.IsConnected);
        Assert.Equal(1, reader.StopWatchingCalls);
    }

    [Fact]
    public void ReaderSessionChanged_RaisesSnapshotChanged()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);
        src.ConnectAsync().GetAwaiter().GetResult();

        PlaybackState? received = null;
        src.SnapshotChanged += s => received = s;

        reader.RaiseSessionChanged(Snap());

        SpinWait.SpinUntil(() => received is not null, TimeSpan.FromSeconds(2));
        Assert.NotNull(received);
        Assert.Equal("Song", received!.Track.Name);
    }

    [Fact]
    public async Task GetSnapshot_DoesNotRequireEnricher()
    {
        // 纯 SMTC 路径：无增强器也要能工作
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var state = await new SystemMediaPlaybackSource(reader).GetSnapshotAsync();
        Assert.NotNull(state);
        Assert.Null(state!.Track.Isrc);   // SMTC 无 ISRC
    }

    private sealed class FakeEnricher : ISpotifyTrackMetadataEnricher
    {
        public TrackInfo? Next { get; set; }
        public Exception? Throw { get; set; }
        public int Calls { get; private set; }

        public Task<TrackInfo?> TryEnrichAsync(TrackInfo smtcTrack, string sourceAppId, CancellationToken ct)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            return Task.FromResult(Next);
        }
    }

    [Fact]
    public async Task EnricherSuccess_UsesEnrichedTrackId()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var enricher = new FakeEnricher
        {
            Next = new TrackInfo
            {
                Id = "spotify-id", Name = "Song", Artist = "Artist",
                Album = "Album", DurationMs = 200000, Isrc = "ISRC1",
            },
        };
        var src = new SystemMediaPlaybackSource(reader, enricher);

        var state = await src.GetSnapshotAsync();

        // Id 保持稳定（合成），真实 ID 落在 SpotifyId
        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
        Assert.Equal("spotify-id", state.Track.SpotifyId);
        Assert.Equal("ISRC1", state.Track.Isrc);
        Assert.Equal(1, enricher.Calls);
    }

    [Fact]
    public async Task TrackId_IsStable_RegardlessOfEnricherResult()
    {
        // 根因回归：Track.Id 必须恒为 SMTC 合成 ID（稳定），
        // 不因增强结果时有时无而变化（否则每首歌都会重复拉歌词）
        var composed = SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist");

        // 无增强器
        var r1 = new FakeSystemMediaSessionReader { Current = Snap() };
        var s1 = await new SystemMediaPlaybackSource(r1).GetSnapshotAsync();
        Assert.Equal(composed, s1!.Track.Id);

        // 增强器返回 null（如换歌瞬间 API 未追上）
        var r2 = new FakeSystemMediaSessionReader { Current = Snap() };
        var s2 = await new SystemMediaPlaybackSource(r2, new FakeEnricher { Next = null })
            .GetSnapshotAsync();
        Assert.Equal(composed, s2!.Track.Id);

        // 增强器返回结果（API 追上后）
        var r3 = new FakeSystemMediaSessionReader { Current = Snap() };
        var enr = new FakeEnricher
        {
            Next = new TrackInfo
            {
                Id = "spotify-real", Name = "Song", Artist = "Artist",
                Album = "Album", DurationMs = 200000, Isrc = "ISRC1",
            },
        };
        var s3 = await new SystemMediaPlaybackSource(r3, enr).GetSnapshotAsync();
        Assert.Equal(composed, s3!.Track.Id);              // Id 仍稳定
        Assert.Equal("spotify-real", s3.Track.SpotifyId);  // 真实 ID 在独立字段
        Assert.Equal("ISRC1", s3.Track.Isrc);
    }

    [Fact]
    public async Task EnricherThrows_FallsBackToSmtc()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var enricher = new FakeEnricher { Throw = new HttpRequestException("boom") };
        var src = new SystemMediaPlaybackSource(reader, enricher);

        var state = await src.GetSnapshotAsync();

        Assert.NotNull(state);
        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }

    [Fact]
    public async Task EnricherReturnsNull_FallsBackToSmtc()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var src = new SystemMediaPlaybackSource(reader, new FakeEnricher { Next = null });

        var state = await src.GetSnapshotAsync();

        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }

    [Fact]
    public async Task NoEnricher_PureSmtc()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var state = await new SystemMediaPlaybackSource(reader).GetSnapshotAsync();
        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }
}
