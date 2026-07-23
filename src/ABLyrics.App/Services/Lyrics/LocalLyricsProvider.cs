using System.IO;
using ABLyrics.App.Configuration;
using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Lyrics;

internal sealed class LocalLyricsProvider
{
    // Windows 文件名上限 255，扣除 ".lrc" 后缀与盘符/目录前缀后给的缓冲。
    // 作用于整段 stem（不含 .lrc）。
    private const int MaxStemLength = 196;

    private readonly string _libraryPath;

    public LocalLyricsProvider(AppSettings settings)
    {
        var configured = settings.Lyrics.LocalPath;
        _libraryPath = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ABLyrics", "lyrics")
            : configured;

        Directory.CreateDirectory(_libraryPath);
    }

    public string LibraryPath => _libraryPath;

    public Task<LyricsCandidate?> GetAsync(TrackInfo track, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var file = FindFile(track);
        if (file is null)
        {
            return Task.FromResult<LyricsCandidate?>(null);
        }

        var content = File.ReadAllText(file);
        return Task.FromResult<LyricsCandidate?>(new LyricsCandidate
        {
            Source = "Local",
            Label = Path.GetFileNameWithoutExtension(file),
            SyncedLyrics = content,
            PlainLyrics = content,
            DurationMs = track.DurationMs,
            Origin = new CandidateOrigin.Local(file),
        });
    }

    public bool HasMatch(TrackInfo track)
    {
        return FindFile(track) is not null;
    }

    public Task ImportAsync(string sourcePath, TrackInfo track)
    {
        var destPath = Path.Combine(_libraryPath, BuildFileName(track));
        File.Copy(sourcePath, destPath, overwrite: true);
        return Task.CompletedTask;
    }

    private string? FindFile(TrackInfo track)
    {
        var files = Directory.EnumerateFiles(_libraryPath, "*.lrc").ToList();
        if (files.Count == 0) return null;

        // 1) 原样 primary
        var primary = BuildFileName(track);
        var exact = FindExact(files, primary);
        if (exact is not null) return exact;

        // 2) 原样 legacy（仅 Album 非空）
        string? legacy = null;
        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            legacy = SanitizeFileName($"{track.Artist} - {track.Name}.lrc");
            exact = FindExact(files, legacy);
            if (exact is not null) return exact;
        }

        // 3) 繁简回退：先 primary 模板变体，再 legacy 变体
        var variantPrimary = FindBestVariantMatch(files, BuildPrimaryNameCandidates(track));
        if (variantPrimary is not null) return variantPrimary;

        if (legacy is not null)
        {
            return FindBestVariantMatch(files, BuildLegacyNameCandidates(track));
        }

        return null;
    }

    private static string? FindExact(IReadOnlyList<string> files, string fileName)
        => files.FirstOrDefault(f =>
            string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));

    private static string? FindBestVariantMatch(IReadOnlyList<string> files, IEnumerable<string> candidates)
    {
        var set = new HashSet<string>(candidates, StringComparer.OrdinalIgnoreCase);
        var hits = files
            .Where(f => set.Contains(Path.GetFileName(f)))
            .ToList();
        if (hits.Count == 0) return null;
        hits.Sort((a, b) =>
            ChineseFilenameMatcher.CompareByPreference(Path.GetFileName(a), Path.GetFileName(b)));
        return hits[0];
    }

    /// <summary>
    /// 暴露给兄弟类复用：按 Artist/Album/Name 繁简变体展开 primary 文件名候选。
    /// </summary>
    internal static IEnumerable<string> BuildPrimaryNameCandidates(TrackInfo track)
    {
        var artists = ChineseFilenameMatcher.Variants(track.Artist);
        var names = ChineseFilenameMatcher.Variants(track.Name);
        var albums = string.IsNullOrWhiteSpace(track.Album)
            ? new[] { string.Empty }
            : ChineseFilenameMatcher.Variants(track.Album);

        foreach (var artist in artists)
        foreach (var album in albums)
        foreach (var name in names)
        {
            yield return BuildFileNamePublic(new TrackInfo
            {
                Id = string.Empty,
                Artist = artist,
                Album = album,
                Name = name,
            });
        }
    }

    private static IEnumerable<string> BuildLegacyNameCandidates(TrackInfo track)
    {
        foreach (var artist in ChineseFilenameMatcher.Variants(track.Artist))
        foreach (var name in ChineseFilenameMatcher.Variants(track.Name))
        {
            yield return SanitizeFileName($"{artist} - {name}.lrc");
        }
    }

    private static string BuildFileName(TrackInfo track) => BuildFileNamePublic(track);

    /// <summary>
    /// 暴露给兄弟类 <see cref="LocalLyricsSearchProvider"/> 复用：候选搜索时也要按
    /// 同样的"Artist - Album - Name.lrc"模板构造 primary 文件名，避免定义两遍。
    /// </summary>
    internal static string BuildFileNamePublic(TrackInfo track)
    {
        var stem = string.IsNullOrWhiteSpace(track.Album)
            ? $"{track.Artist} - {track.Name}"
            : $"{track.Artist} - {track.Album} - {track.Name}";
        return SanitizeFileName(TruncateToLimit(stem) + ".lrc");
    }

    private static string TruncateToLimit(string stem)
    {
        if (stem.Length <= MaxStemLength)
        {
            return stem;
        }

        // Name 不可动，Artist 也尽量保留；超出预算从 Album 段截断。
        // stem 形如 "Artist - Album - Name" 或 "Artist - Name"。
        var parts = stem.Split(" - ");
        if (parts.Length == 0)
        {
            return stem[..MaxStemLength];
        }

        var name = parts[^1];
        var artist = parts.Length >= 2 ? parts[0] : string.Empty;
        var album = parts.Length >= 3 ? string.Join(" - ", parts[1..^1]) : string.Empty;

        // 预留 "Artist - " + " - " + "..." (3) + Album
        var fixedOverhead = artist.Length + 6; // " - " 分隔 + "..."
        if (name.Length + fixedOverhead >= MaxStemLength)
        {
            // 极端兜底：连 name 都放不下时直接截 stem 末尾（不应发生，name 通常 < 100）
            return stem[..MaxStemLength];
        }

        var albumBudget = MaxStemLength - name.Length - fixedOverhead;
        if (albumBudget <= 0)
        {
            album = string.Empty;
        }
        else if (album.Length > albumBudget)
        {
            album = album[..Math.Max(0, albumBudget - 3)] + "...";
        }

        return string.IsNullOrEmpty(album)
            ? $"{artist} - {name}"
            : $"{artist} - {album} - {name}";
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c));
    }
}
