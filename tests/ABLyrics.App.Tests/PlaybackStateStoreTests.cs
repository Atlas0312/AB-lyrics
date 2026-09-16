using System.IO;
using ABLyrics.App.Configuration;
using Xunit;

namespace ABLyrics.App.Tests;

public class PlaybackStateStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public PlaybackStateStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ABLyricsTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "playback-state.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Load_WhenFileMissing_ReturnsDefaultSystemMedia()
    {
        var settings = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", settings.ActiveSource);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsActiveSource()
    {
        var store = new PlaybackStateStore(_path);
        store.Save(new PlaybackSettings { ActiveSource = "SystemMedia" });
        var loaded = store.Load();
        Assert.Equal("SystemMedia", loaded.ActiveSource);
    }

    [Fact]
    public void Load_WhenFileCorrupted_ReturnsDefault()
    {
        File.WriteAllText(_path, "{ not json");
        var loaded = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", loaded.ActiveSource);
    }
}

public class PlaybackStateStoreMigrationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"pb-{Guid.NewGuid():N}.json");

    public void Dispose() { if (File.Exists(_path)) File.Delete(_path); }

    [Fact]
    public void MissingFile_DefaultsToSystemMedia_EnhancedOn()
    {
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
        Assert.True(s.SpotifyEnhanced);
    }

    [Fact]
    public void LegacySpotify_MigratesToSystemMedia_EnhancedOn()
    {
        File.WriteAllText(_path, "{\"ActiveSource\":\"Spotify\"}");
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
        Assert.True(s.SpotifyEnhanced);
    }

    [Fact]
    public void SystemMediaWithoutField_EnhancedDefaultsOn()
    {
        File.WriteAllText(_path, "{\"ActiveSource\":\"SystemMedia\"}");
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
        Assert.True(s.SpotifyEnhanced);
    }

    [Fact]
    public void ExplicitEnhancedFalse_IsPreserved()
    {
        File.WriteAllText(_path, "{\"ActiveSource\":\"SystemMedia\",\"SpotifyEnhanced\":false}");
        Assert.False(new PlaybackStateStore(_path).Load().SpotifyEnhanced);
    }

    [Fact]
    public void CorruptJson_FallsBackSafely()
    {
        File.WriteAllText(_path, "{ not json");
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
    }

    [Fact]
    public void Save_ForcesSystemMedia()
    {
        var store = new PlaybackStateStore(_path);
        store.Save(new PlaybackSettings { ActiveSource = "Spotify" });
        Assert.Equal("SystemMedia", store.Load().ActiveSource);
    }
}
