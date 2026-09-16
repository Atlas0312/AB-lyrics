using System.Text.RegularExpressions;

namespace ABLyrics.App.Models;

/// <summary>
/// SMTC 端曲目 ID 合成 + Spotify 增强缓存键。
/// 与 Configuration.TrackKey（override store 查找用）用途不同，必须共存。
/// </summary>
internal static class SmtcTrackKey
{
    // 半角/全角圆括号、方括号、中文书名号内的 feat/with/featuring 段落
    private static readonly Regex ParenContentRegex = new(
        @"[\(\[【（][^\)\]】）]*?(?:feat\.?|with|featuring)[^\)\]】）]*?[\)\]】）]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>规范化：trim → 小写 → 去括号内 feat/with → 多空白合一。不去标点（保护 "AC/DC"）。</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var s = value.Trim().ToLowerInvariant();
        s = ParenContentRegex.Replace(s, string.Empty);
        s = WhitespaceRegex.Replace(s, " ");
        return s.Trim();
    }

    /// <summary>合成 SMTC 端曲目 ID：AppId|曲名|艺人。</summary>
    public static string Compose(string appId, string title, string artist)
        => $"{Normalize(appId)}|{Normalize(title)}|{Normalize(artist)}";
}
