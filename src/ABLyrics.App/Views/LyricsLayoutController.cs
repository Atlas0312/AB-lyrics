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
        if (shouldCenterTrackInfo)
        {
            Grid.SetColumn(trackInfoPanel, 1);
            Grid.SetColumnSpan(trackInfoPanel, 1);
            trackInfoPanel.HorizontalAlignment = HorizontalAlignment.Center;
            lyricsPanel.Visibility = Visibility.Collapsed;
            if (statusPanel is not null) statusPanel.Visibility = Visibility.Collapsed;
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
