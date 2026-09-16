using ABLyrics.App.Models;
using Xunit;

namespace ABLyrics.App.Tests;

public class SmtcTrackKeyNormalizeTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("Hello", "hello")]
    [InlineData("  Hello  ", "hello")]
    [InlineData("Song  (feat.  X)", "song")]
    [InlineData("Song [feat. Y]", "song")]
    [InlineData("Song（feat. Z）", "song")]
    [InlineData("Song【with W】", "song")]
    [InlineData("Song\tName\nHere", "song name here")]
    public void Normalize_AppliesRules(string? input, string expected)
        => Assert.Equal(expected, SmtcTrackKey.Normalize(input));

    [Fact]
    public void Normalize_PreservesPunctuation()
    {
        Assert.Equal("ac/dc", SmtcTrackKey.Normalize("AC/DC"));
        Assert.Equal("song - remix", SmtcTrackKey.Normalize("Song - Remix"));
    }

    [Fact]
    public void Compose_IsStableAndCaseInsensitive()
    {
        Assert.Equal(
            SmtcTrackKey.Compose("Spotify.exe", "Hello", "World"),
            SmtcTrackKey.Compose("spotify.exe", "hello", "world"));
        Assert.Equal("spotify.exe|hello|world",
            SmtcTrackKey.Compose("Spotify.exe", "Hello", "World"));
    }

    [Fact]
    public void Compose_DifferentAppId_Differs()
        => Assert.NotEqual(
            SmtcTrackKey.Compose("Spotify.exe", "A", "B"),
            SmtcTrackKey.Compose("QQMusic.exe", "A", "B"));
}
