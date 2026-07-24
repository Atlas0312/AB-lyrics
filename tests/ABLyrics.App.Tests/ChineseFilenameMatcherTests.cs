using ABLyrics.App.Services.Lyrics;
using Xunit;

namespace ABLyrics.App.Tests;

public class ChineseFilenameMatcherTests
{
    [Fact]
    public void Variants_IncludesOriginalAndBothScripts()
    {
        var variants = ChineseFilenameMatcher.Variants("台湾");
        Assert.Contains("台湾", variants);
        Assert.Contains(ChineseFilenameMatcher.ToSimplified("台湾"), variants);
        Assert.Contains(ChineseFilenameMatcher.ToTraditional("台湾"), variants);
    }

    [Fact]
    public void Variants_DedupesWhenAlreadySimplified()
    {
        // 纯 ASCII：t2s/s2t 与原样相同 → 只保留一项
        var variants = ChineseFilenameMatcher.Variants("Artist");
        Assert.Equal(new[] { "Artist" }, variants.ToArray());
    }

    [Fact]
    public void Variants_NullOrWhiteSpace_ReturnsEmpty()
    {
        Assert.Empty(ChineseFilenameMatcher.Variants(null));
        Assert.Empty(ChineseFilenameMatcher.Variants("  "));
    }

    [Fact]
    public void CompareByPreference_SimplifiedBeatsTraditional()
    {
        var simplified = "周杰伦 - 晴天.lrc";
        var traditional = ChineseFilenameMatcher.ToTraditional(simplified);
        Assert.True(ChineseFilenameMatcher.CompareByPreference(simplified, traditional) < 0);
    }

    [Fact]
    public void CompareByPreference_SameScript_ShorterWins()
    {
        Assert.True(ChineseFilenameMatcher.CompareByPreference("A - B.lrc", "A - Album - B.lrc") < 0);
    }

    [Fact]
    public void FuzzyMatch_AcceptsTraditionalFileAgainstSimplifiedQuery()
    {
        var artist = "周杰伦";
        var name = "晴天";
        var fileName = ChineseFilenameMatcher.ToTraditional($"{artist} - {name}.lrc");
        Assert.True(ChineseFilenameMatcher.FuzzyMatch(fileName, artist, name));
    }

    [Fact]
    public void FuzzyMatch_RejectsWhenArtistMissing()
    {
        Assert.False(ChineseFilenameMatcher.FuzzyMatch("其他歌手 - 晴天.lrc", "周杰伦", "晴天"));
    }

    [Fact]
    public void FuzzyMatch_TitleEqualsAlbum_DoesNotMatchOtherAlbumTracks()
    {
        // 曲名与专辑同名时，旧逻辑用整文件名 Contains，会误中同专其它曲
        Assert.False(ChineseFilenameMatcher.FuzzyMatch(
            "陈粒 - 悠长假期 - 实用音乐.lrc", "陈粒", "悠长假期"));
        Assert.True(ChineseFilenameMatcher.FuzzyMatch(
            "陈粒 - 悠长假期 - 悠长假期.lrc", "陈粒", "悠长假期"));
    }

    [Fact]
    public void FuzzyMatch_NonStandardDash_StillUsesSubstring()
    {
        Assert.True(ChineseFilenameMatcher.FuzzyMatch("Artist-Song.lrc", "Artist", "Song"));
    }
}
