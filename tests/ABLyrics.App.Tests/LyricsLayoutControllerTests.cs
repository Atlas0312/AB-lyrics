using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using ABLyrics.App.Views;
using Xunit;

namespace ABLyrics.App.Tests;

public class LyricsLayoutControllerTests
{
    [Fact]
    public void ApplyAppBarLayout_StatusPanelNull_KeepsLyricsVisible()
    {
        // statusPanel null 时退化为旧行为（不引入 UI 依赖断言，仅确保不抛）
        RunOnSTA(() =>
        {
            var track = new StackPanel();
            var lyrics = new StackPanel();
            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, statusPanel: null, statusText: null, false);
            Assert.Equal(Visibility.Visible, lyrics.Visibility);
        });
    }

    [Fact]
    public void ApplyAppBarLayout_StatusTextEmpty_CollapsesStatusPanel()
    {
        RunOnSTA(() =>
        {
            var track = new StackPanel();
            var lyrics = new StackPanel();
            var status = new TextBlock();

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, statusText: string.Empty, false);

            Assert.Equal(Visibility.Collapsed, status.Visibility);
            Assert.Equal(Visibility.Visible, lyrics.Visibility);
        });
    }

    [Fact]
    public void ApplyAppBarLayout_StatusTextNonEmpty_ShowsStatusPanel()
    {
        RunOnSTA(() =>
        {
            var track = new StackPanel();
            var lyrics = new StackPanel();
            var status = new TextBlock();

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, statusText: "正在尝试 LRCLIB…", false);

            Assert.Equal(Visibility.Visible, status.Visibility);
        });
    }

    [Fact]
    public void ApplyAppBarLayout_StatusTextEmpty_HidesPanel_EvenIfTextBlockHasStaleText()
    {
        // 模拟 threadpool 顺序：ApplyLayout 排队先跑，binding refresh 还没更新 TextBlock.Text。
        // 应以数据源 statusText 为准，不读 statusPanel.Text。
        RunOnSTA(() =>
        {
            var track = new StackPanel();
            var lyrics = new StackPanel();
            var status = new TextBlock { Text = "过时的旧值" };

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, statusText: string.Empty, false);

            Assert.Equal(Visibility.Collapsed, status.Visibility);
        });
    }

    [Fact]
    public void ApplyAppBarLayout_StatusTextNonEmpty_ShowsPanel_EvenIfTextBlockIsEmpty()
    {
        // 反向：ApplyLayout 先跑时 binding 还没刷，TextBlock.Text 还是空。
        // 数据源 statusText 非空，应仍然显示。
        RunOnSTA(() =>
        {
            var track = new StackPanel();
            var lyrics = new StackPanel();
            var status = new TextBlock();

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, statusText: "正在尝试 LRCLIB…", false);

            Assert.Equal(Visibility.Visible, status.Visibility);
        });
    }

    [Fact]
    public void ApplyAppBarLayout_CenterTrackInfo_StatusNonEmpty_ShowsPanel()
    {
        // RC3 回归：无歌词帧（shouldCenterTrackInfo=true）时，若存在状态/错误文本
        // （如 403「获取播放状态失败…」），状态文本也应显示——旧实现无条件 Collapsed，导致用户看不见任何提示。
        RunOnSTA(() =>
        {
            var track = new StackPanel();
            var lyrics = new StackPanel();
            var status = new TextBlock();

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, "获取播放状态失败 (403)…", shouldCenterTrackInfo: true);

            Assert.Equal(Visibility.Visible, status.Visibility);
            Assert.Equal(Visibility.Collapsed, lyrics.Visibility);
        });
    }

    [Fact]
    public void ApplyAppBarLayout_CenterTrackInfo_StatusEmpty_HidesPanel()
    {
        // RC3：无歌词帧且无状态文本时，状态面板仍应隐藏（正常空闲态，避免空白占位）。
        RunOnSTA(() =>
        {
            var track = new StackPanel();
            var lyrics = new StackPanel();
            var status = new TextBlock();

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, statusText: string.Empty, shouldCenterTrackInfo: true);

            Assert.Equal(Visibility.Collapsed, status.Visibility);
        });
    }

    // WPF 控件（Panel / TextBlock）必须在 STA 线程上构造；
    // xunit 默认跑在 MTA 上，所以包一层用 STA 线程执行测试体。
    private static void RunOnSTA(Action body)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (caught is not null)
        {
            ExceptionDispatchInfo.Capture(caught).Throw();
        }
    }
}