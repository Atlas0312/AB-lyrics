using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ABLyrics.App.Models;
using ABLyrics.App.Services.Playback;
using ABLyrics.App.Services.Spotify;
using Xunit;

namespace ABLyrics.App.Tests;

public class SpotifyTrackMetadataEnricherTests
{
    /// <summary>可控的 Spotify 播放服务替身。</summary>
    private sealed class FakePlayback : ISpotifyPlaybackService
    {
        public int Calls { get; private set; }
        public PlaybackState? Next { get; set; }
        public Exception? Throw { get; set; }

        public Task<PlaybackState?> GetCurrentPlaybackAsync(CancellationToken ct = default)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            return Task.FromResult(Next);
        }
    }

    private sealed class FakeAuth : ISpotifyAuthService
    {
        public bool IsAuthenticated { get; set; } = true;
#pragma warning disable CS0067
        public event Action<string>? AuthenticationFailed;
#pragma warning restore CS0067
        public Task EnsureAuthenticatedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task LoginInteractiveAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> TryRestoreSessionAsync(CancellationToken ct = default) => Task.FromResult(IsAuthenticated);
        public Task<string> GetAccessTokenAsync(CancellationToken ct = default) => Task.FromResult("token");
        public Task ForceRefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Logout(string? reason = null) => IsAuthenticated = false;
    }

    private static TrackInfo SmtcTrack(string name = "Song", string artist = "Artist")
        => new() { Id = "smtc-key", Name = name, Artist = artist, Album = "Album", DurationMs = 200000 };

    private static PlaybackState SpotifyState(string name = "Song")
        => new()
        {
            Track = new TrackInfo
            {
                Id = "spotify-real-id", Name = name, Artist = "Artist",
                Album = "Album", DurationMs = 200000, Isrc = "USRC12345678",
            },
            ProgressMs = 5000,
            IsPlaying = true,
        };

    private static SpotifyTrackMetadataEnricher Build(
        FakePlayback playback, FakeAuth auth, bool enhanced = true)
        => new(playback, auth, () => enhanced, new SpotifyEnrichmentCache());

    [Fact]
    public async Task HappyPath_OverridesTrackIdAndIsrc()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());

        var result = await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);

        Assert.NotNull(result);
        Assert.Equal("smtc-key", result!.Id);                 // Id 保持稳定（合成）
        Assert.Equal("spotify-real-id", result.SpotifyId);     // 真实 ID 在独立字段
        Assert.Equal("USRC12345678", result.Isrc);
        Assert.Equal("Song", result.Name);
        Assert.Equal("Album", result.Album);
    }

    [Fact]
    public async Task SwitchOff_SkipsApi()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth(), enhanced: false);
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task NotAuthenticated_SkipsApi()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth { IsAuthenticated = false });
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task NonSpotifyApp_SkipsApi()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "QQMusic.exe", default));
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task TitleMismatch_SkipsEnrichment()
    {
        var p = new FakePlayback { Next = SpotifyState(name: "Different Song") };
        var e = Build(p, new FakeAuth());
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(name: "Song"), "Spotify.exe", default));
        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public async Task TitleMatch_IsCaseInsensitive()
    {
        var p = new FakePlayback { Next = SpotifyState(name: "SONG") };
        var e = Build(p, new FakeAuth());
        Assert.NotNull(await e.TryEnrichAsync(SmtcTrack(name: "song"), "Spotify.exe", default));
    }

    [Fact]
    public async Task ApiThrows_ReturnsNull_NoException()
    {
        var p = new FakePlayback { Throw = new HttpRequestException("boom") };
        var e = Build(p, new FakeAuth());
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
    }

    [Fact]
    public async Task ApiReturnsNull_ReturnsNull()
    {
        var p = new FakePlayback { Next = null };
        var e = Build(p, new FakeAuth());
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
    }

    [Fact]
    public async Task SecondCallWithinTtl_UsesCache_NoSecondApiCall()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());
        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);
        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);
        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public async Task Failure_IsCached_NoRepeatApiCall()
    {
        var p = new FakePlayback { Throw = new HttpRequestException("boom") };
        var e = Build(p, new FakeAuth());
        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);
        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);
        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public async Task DifferentTrack_TriggersFreshApiCall()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());
        await e.TryEnrichAsync(SmtcTrack(name: "Song"), "Spotify.exe", default);
        p.Next = SpotifyState(name: "Other");
        await e.TryEnrichAsync(SmtcTrack(name: "Other"), "Spotify.exe", default);
        Assert.Equal(2, p.Calls);
    }
}
