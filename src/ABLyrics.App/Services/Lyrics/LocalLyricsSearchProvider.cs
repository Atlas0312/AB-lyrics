using System.Diagnostics;
using System.IO;
using ABLyrics.App.Configuration;
using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Lyrics;

/// <summary>
/// 本地歌词库的"多候选"搜索提供者：基于现有 <see cref="LocalLyricsProvider"/> 的
/// 文件命名模板做 primary 匹配（含繁简变体），再叠加 Artist + Name 繁简模糊匹配。
/// 返回的候选会同步读盘把内容附上，UI 不必再二次访问文件系统。
/// 与 <see cref="LocalLyricsProvider"/> 并存，不修改后者任何现有行为。
/// </summary>
public sealed class LocalLyricsSearchProvider
{
    private readonly string _libraryPath;

    public LocalLyricsSearchProvider(AppSettings settings)
    {
        var configured = settings.Lyrics.LocalPath;
        _libraryPath = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ABLyrics", "lyrics")
            : configured;

        Directory.CreateDirectory(_libraryPath);
    }

    /// <summary>
    /// 手动关键词模糊匹配：按文件名（含扩展名去之）子串不区分大小写，
    /// 或文件内容包含关键词（不区分大小写）命中。返回候选按文件名短度升序。
    /// </summary>
    public IReadOnlyList<LyricsCandidate> SearchByKeyword(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return Array.Empty<LyricsCandidate>();
        }
        if (!Directory.Exists(_libraryPath))
        {
            return Array.Empty<LyricsCandidate>();
        }

        var needle = keyword.Trim();
        var matches = new List<(string path, string fileName)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(_libraryPath, "*.lrc"))
            {
                var fname = Path.GetFileNameWithoutExtension(file);
                if (fname.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matches.Add((file, Path.GetFileName(file)));
                    continue;
                }
                // 文件名未命中 → 试内容
                try
                {
                    var content = File.ReadAllText(file);
                    if (content.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matches.Add((file, Path.GetFileName(file)));
                    }
                }
                catch
                {
                    // 读取失败跳过
                }
            }
        }
        catch
        {
            return Array.Empty<LyricsCandidate>();
        }

        matches.Sort((a, b) => a.fileName.Length.CompareTo(b.fileName.Length));

        var result = new List<LyricsCandidate>(matches.Count);
        foreach (var (path, _) in matches)
        {
            string content;
            try { content = File.ReadAllText(path); }
            catch (Exception ex)
            {
                // 单个文件解析失败（编码/格式异常）：跳过该文件继续下一个，不影响整个搜索。
                Debug.WriteLine($"[LocalLyricsSearchProvider] 跳过无法解析的歌词文件: {ex.Message}");
                continue;
            }
            result.Add(new LyricsCandidate
            {
                Source = "Local",
                Label = Path.GetFileNameWithoutExtension(path),
                SyncedLyrics = content,
                PlainLyrics = content,
                DurationMs = 0,
                Origin = new CandidateOrigin.Local(path),
            });
        }
        return result;
    }

    /// <summary>
    /// 暴露库目录，便于 Step 6 的探活判定。
    /// </summary>
    public string LibraryPath => _libraryPath;

    /// <summary>
    /// 多候选搜索。返回候选按"简体 &gt; 繁体 &gt; 短文件名"偏好排序。
    /// 去重按文件路径（OrdinalIgnoreCase）——同一文件被 primary + 模糊双重匹配只列一次。
    /// </summary>
    public IReadOnlyList<LyricsCandidate> Search(TrackInfo track)
    {
        if (!Directory.Exists(_libraryPath))
        {
            return Array.Empty<LyricsCandidate>();
        }

        var artist = track.Artist ?? string.Empty;
        var name = track.Name ?? string.Empty;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = new List<(string path, string fileName)>();

        // 1) primary：原样 + 繁简变体文件名（Variants 已含原样）
        foreach (var candidateName in LocalLyricsProvider.BuildPrimaryNameCandidates(track))
            TryAdd(Path.Combine(_libraryPath, candidateName), seen, matches);

        // 2) 模糊：文件名同时包含 Artist 与 Name（任一方可用繁简变体命中）
        if (artist.Length > 0 && name.Length > 0)
        {
            foreach (var file in Directory.EnumerateFiles(_libraryPath, "*.lrc"))
            {
                var fname = Path.GetFileName(file);
                if (ChineseFilenameMatcher.FuzzyMatch(fname, artist, name))
                    TryAdd(file, seen, matches);
            }
        }

        // 3) 排序：简体 > 繁体 > 短名
        matches.Sort((a, b) =>
            ChineseFilenameMatcher.CompareByPreference(a.fileName, b.fileName));

        // 4) 读盘 + 转 Candidate
        var result = new List<LyricsCandidate>(matches.Count);
        foreach (var (path, _) in matches)
        {
            string content;
            try
            {
                content = File.ReadAllText(path);
            }
            catch
            {
                // 单文件读取失败不应拖累整体结果
                continue;
            }

            result.Add(new LyricsCandidate
            {
                Source = "Local",
                Label = Path.GetFileNameWithoutExtension(path),
                SyncedLyrics = content,
                PlainLyrics = content,
                DurationMs = track.DurationMs,
                Origin = new CandidateOrigin.Local(path),
            });
        }
        return result;
    }

    private static void TryAdd(
        string path,
        HashSet<string> seen,
        List<(string path, string fileName)> matches)
    {
        if (!File.Exists(path)) return;
        if (!seen.Add(path)) return;

        matches.Add((path, Path.GetFileName(path)));
    }
}
