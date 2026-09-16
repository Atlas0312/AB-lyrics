using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ABLyrics.App.Services;

/// <summary>
/// 进度审计日志（JSONL）。用于真机验证：
/// ① computed 增量是否连续（抓跳变）
/// ② computed 与真实 SMTC 位置的偏差（抓漂移）
/// ③ 暂停段是否冻结（抓状态错乱）
/// 仅 DEBUG 构建写盘；Release 下 Write 为空操作（零 IO 开销）。
/// </summary>
internal static class ProgressAuditLogger
{
    private static readonly object Lock = new();
    private static string? _path;

    // 宽松编码：让中文歌词在日志里保持可读（真机人眼验证），引号仍正常转义为 \"
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>默认落盘路径：应用目录下 logs/progress-audit.jsonl</summary>
    public static string DefaultPath => Path.Combine(
        AppContext.BaseDirectory, "logs", "progress-audit.jsonl");

    /// <summary>
    /// 追加一行审计记录。DEBUG 下写盘，Release 下空操作。
    /// 任何异常都被吞掉——审计失败绝不能影响播放。
    /// </summary>
    public static void Write(string jsonLine)
    {
#if DEBUG
        try
        {
            _path ??= DefaultPath;
            var dir = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(dir);
            lock (Lock) { File.AppendAllText(_path, jsonLine + "\n", Encoding.UTF8); }
        }
        catch { /* 审计失败绝不影响播放 */ }
#endif
    }

    /// <summary>
    /// 把一次采样格式化为 JSON 行。
    /// <c>dev</c> = rawPosition - computed，用于直观判断漂移。
    /// </summary>
    public static string FormatLine(
        DateTimeOffset now, long anchorPositionMs, DateTimeOffset lastUpdatedAt,
        long computedMs, long rawPositionMs, DateTimeOffset rawLastUpdatedAt,
        bool isPlaying, string trackId, string line)
        => JsonSerializer.Serialize(new
        {
            utc = now.ToString("O"),
            anchorPos = anchorPositionMs,
            anchorAt = lastUpdatedAt.ToString("O"),
            computed = computedMs,
            rawPosition = rawPositionMs,
            rawAt = rawLastUpdatedAt.ToString("O"),
            dev = rawPositionMs - computedMs,
            isPlaying,
            trackId,
            line,
        }, JsonOptions);
}
