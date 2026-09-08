using System.Diagnostics;

namespace ABLyrics.App.Services;

/// <summary>打开 Spotify 曲目 URI。静默失败改为记录日志（原为吞异常）。</summary>
public static class SpotifyLauncher
{
    public static void OpenTrack(string? trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return;
        try
        {
            Process.Start(new ProcessStartInfo("spotify:track:" + trackId) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 不再静默：记录日志便于排查（如 Spotify 未安装时 UseShellExecute 抛异常）
            Debug.WriteLine($"[SpotifyLauncher] 打开曲目失败: {trackId} - {ex.Message}");
        }
    }
}
