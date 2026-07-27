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
            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, statusPanel: null, false);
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
            var status = new TextBlock { Text = string.Empty };

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, false);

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
            var status = new TextBlock { Text = "正在尝试 LRCLIB…" };

            LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, false);

            Assert.Equal(Visibility.Visible, status.Visibility);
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