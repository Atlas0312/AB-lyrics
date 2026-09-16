using ABLyrics.App.Models;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

public class SpotifyEnrichmentCacheTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 10, 0, 0, TimeSpan.Zero);
    private const int TtlMs = 5000;

    private static TrackInfo Track(string name = "Song")
        => new() { Id = "id", Name = name, Artist = "A", Album = "Al" };

    [Fact]
    public void Miss_WhenEmpty()
        => Assert.False(new SpotifyEnrichmentCache().TryGet("k", T0, TtlMs, out _));

    [Fact]
    public void Hit_WithinTtl()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", Track(), T0);
        Assert.True(c.TryGet("k", T0.AddMilliseconds(4000), TtlMs, out var v));
        Assert.Equal("Song", v!.Name);
    }

    [Fact]
    public void Miss_AfterTtl()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", Track(), T0);
        Assert.False(c.TryGet("k", T0.AddMilliseconds(5001), TtlMs, out _));
    }

    [Fact]
    public void NullResult_IsAlsoCached()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", null, T0);
        Assert.True(c.TryGet("k", T0.AddMilliseconds(1000), TtlMs, out var v));
        Assert.Null(v);
    }

    [Fact]
    public void DifferentKeys_AreIsolated()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("a", Track("A"), T0);
        Assert.False(c.TryGet("b", T0, TtlMs, out _));
    }

    [Fact]
    public void ExpiredEntry_IsReplacedOnNextSet()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", Track("Old"), T0);
        c.Set("k", Track("New"), T0.AddMilliseconds(6000));
        Assert.True(c.TryGet("k", T0.AddMilliseconds(6100), TtlMs, out var v));
        Assert.Equal("New", v!.Name);
    }
}
