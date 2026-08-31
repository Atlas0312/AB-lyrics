using System.Windows;
using System.Windows.Controls;

namespace ABLyrics.App.Views;

internal static class LyricsLayoutController
{
    public static void ApplyAppBarLayout(
        Panel trackInfoPanel,
        UIElement lyricsPanel,
        bool shouldCenterTrackInfo)
    {
        if (shouldCenterTrackInfo)
        {
            Grid.SetColumn(trackInfoPanel, 1);
            Grid.SetColumnSpan(trackInfoPanel, 1);
            trackInfoPanel.HorizontalAlignment = HorizontalAlignment.Center;
            lyricsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        Grid.SetColumn(trackInfoPanel, 0);
        Grid.SetColumnSpan(trackInfoPanel, 1);
        trackInfoPanel.HorizontalAlignment = HorizontalAlignment.Left;
        lyricsPanel.Visibility = Visibility.Visible;
    }

    public static void ApplyAppBarLayout(
        Panel trackInfoPanel,
        UIElement lyricsPanel,
        TextBlock? statusPanel,
        string? statusText,
        bool shouldCenterTrackInfo)
    {
        // 有歌词帧：布局到左侧，状态文本依据 statusText 显示。
        // 无歌词帧（shouldCenterTrackInfo=true）：曲名居中；此时若存在状态/错误文本
        // （如 403「获取播放状态失败…」/「正在监听播放…」）也必须显示，否则用户看不见任何提示。
        // 铁律：状态面板的可见性只取决于 statusText 是否为空，无论是否有歌词帧。
        if (shouldCenterTrackInfo)
        {
            Grid.SetColumn(trackInfoPanel, 1);
            Grid.SetColumnSpan(trackInfoPanel, 1);
            trackInfoPanel.HorizontalAlignment = HorizontalAlignment.Center;
            lyricsPanel.Visibility = Visibility.Collapsed;
            if (statusPanel is not null)
            {
                statusPanel.Visibility = string.IsNullOrEmpty(statusText)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
            return;
        }

        Grid.SetColumn(trackInfoPanel, 0);
        Grid.SetColumnSpan(trackInfoPanel, 1);
        trackInfoPanel.HorizontalAlignment = HorizontalAlignment.Left;
        lyricsPanel.Visibility = Visibility.Visible;
        if (statusPanel is not null)
        {
            // 用数据源 statusText 而不是 statusPanel.Text：避免 OnCoordinatorPropertyChanged
            // 在 threadpool 触发时，ApplyLayout 与 WPF binding refresh 在 UI dispatcher 上
            // 竞争先后顺序，导致读到的 Text 是旧值（空），Visibility 被错设为 Collapsed。
            statusPanel.Visibility = string.IsNullOrEmpty(statusText)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    public static void ApplyOverlayLayout(
        Panel trackInfoPanel,
        UIElement lyricsPanel,
        bool shouldCenterTrackInfo)
    {
        trackInfoPanel.HorizontalAlignment = shouldCenterTrackInfo
            ? HorizontalAlignment.Center
            : HorizontalAlignment.Left;
        lyricsPanel.Visibility = shouldCenterTrackInfo ? Visibility.Collapsed : Visibility.Visible;
    }
}
