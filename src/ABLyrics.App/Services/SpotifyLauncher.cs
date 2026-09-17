using System.Diagnostics;

namespace ABLyrics.App.Services;

/// <summary>打开 Spotify 曲目 URI。静默失败改为记录日志（原为吞异常）。</summary>
public static class SpotifyLauncher
{
    public static void OpenTrack(string? trackId)
    {
        // 无真实 Spotify ID（未登录/非 Spotify/增强未命中）时退回「只唤起 Spotify」：
        // 没 ID 硬拼 spotify:track:<合成ID> 会得到无效 URI，Spotify 只亮主窗口。
        var target = string.IsNullOrWhiteSpace(trackId)
            ? "spotify:"
            : "spotify:track:" + trackId;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 不再静默：记录日志便于排查（如 Spotify 未安装时 UseShellExecute 抛异常）
            Debug.WriteLine($"[SpotifyLauncher] 打开曲目失败: {trackId} - {ex.Message}");
        }
    }
}
