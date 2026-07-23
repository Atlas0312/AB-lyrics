using OpenccNetLib;

namespace ABLyrics.App.Services.Lyrics;

/// <summary>
/// 本地歌词文件名繁简兼容：生成 t2s/s2t 变体，并提供多命中偏好比较与模糊子串判定。
/// </summary>
internal static class ChineseFilenameMatcher
{
    private static readonly Opencc T2S = new("t2s");
    private static readonly Opencc S2T = new("s2t");

    public static string ToSimplified(string value) => T2S.Convert(value);
    public static string ToTraditional(string value) => S2T.Convert(value);

    /// <summary>原样 + t2s + s2t，OrdinalIgnoreCase 去重；空输入返回空列表。</summary>
    public static IReadOnlyList<string> Variants(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
        var raw = value.Trim();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { raw };
        set.Add(ToSimplified(raw));
        set.Add(ToTraditional(raw));
        return set.ToList();
    }

    /// <summary>
    /// 简体文件名优先，其次繁体，再短文件名。
    /// 返回负值表示 <paramref name="left"/> 更优。
    /// </summary>
    public static int CompareByPreference(string left, string right)
    {
        var byScript = ScriptRank(left).CompareTo(ScriptRank(right));
        if (byScript != 0) return byScript;
        return left.Length.CompareTo(right.Length);
    }

    /// <summary>
    /// 文件名是否同时包含 Artist 与 Name（大小写不敏感），任一方可用繁简变体命中。
    /// </summary>
    public static bool FuzzyMatch(string fileName, string artist, string name)
    {
        if (string.IsNullOrEmpty(artist) || string.IsNullOrEmpty(name)) return false;
        var lower = fileName.ToLowerInvariant();
        return Variants(artist).Any(a => lower.Contains(a.ToLowerInvariant()))
            && Variants(name).Any(n => lower.Contains(n.ToLowerInvariant()));
    }

    // 0=明确简体, 1=明确繁体, 2=中性（ASCII / 混排 / 繁简同形）
    private static int ScriptRank(string fileName)
    {
        var s = ToSimplified(fileName);
        var t = ToTraditional(fileName);
        var isSimp = string.Equals(fileName, s, StringComparison.Ordinal);
        var isTrad = string.Equals(fileName, t, StringComparison.Ordinal);
        if (isSimp && !isTrad) return 0;
        if (isTrad && !isSimp) return 1;
        return 2;
    }
}
