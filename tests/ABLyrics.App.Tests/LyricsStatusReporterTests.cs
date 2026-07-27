using System.ComponentModel;
using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

public class LyricsStatusReporterTests
{
    [Fact]
    public void BeginLoading_Lrclib_SetsStatusTextAndLoadingState()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");

        Assert.Equal("正在尝试 LRCLIB…", r.StatusText);
        Assert.Equal(LyricsStatusState.Loading, r.StatusState);
    }

    [Fact]
    public void BeginLoading_Netease_SetsStatusText()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("Netease");

        Assert.Equal("正在尝试 Netease…", r.StatusText);
        Assert.Equal(LyricsStatusState.Loading, r.StatusState);
    }

    [Fact]
    public void MarkSuccess_AfterBeginLoading_KeepsTextAndTransitionsToSuccess()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");
        r.MarkSuccess();

        Assert.Equal("正在尝试 LRCLIB…", r.StatusText);
        Assert.Equal(LyricsStatusState.Success, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Lrclib_SetsNotFoundTextAndFailureState()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");
        r.MarkFailure("LRCLIB");

        Assert.Equal("lrclib 未找到歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Netease_SetsNotFoundText()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("Netease");
        r.MarkFailure("Netease");

        Assert.Equal("Netease 未找到歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Local_SetsNotFoundText()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("Local");

        Assert.Equal("本地未找到歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void Clear_ResetsToNoneAndEmpty()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("LRCLIB");
        r.Clear();

        Assert.Equal(string.Empty, r.StatusText);
        Assert.Equal(LyricsStatusState.None, r.StatusState);
    }

    [Fact]
    public void BeginLoading_AfterFailure_OverwritesAndTransitionsToLoading()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("LRCLIB");
        r.BeginLoading("Netease");

        Assert.Equal("正在尝试 Netease…", r.StatusText);
        Assert.Equal(LyricsStatusState.Loading, r.StatusState);
    }

    [Fact]
    public void MarkFailure_AllExhausted_SetsFinalText()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("Final");

        Assert.Equal("暂无歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Override_SetsOverrideFailureText()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("Override");

        Assert.Equal("覆盖项源暂不可用，请稍候重试", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void MarkFailure_UnknownSource_UsesFallbackPattern()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("Spotify");

        Assert.Equal("Spotify 未找到歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void BeginLoading_FiresLoadingStartedEvent()
    {
        var r = new LyricsStatusReporter();
        var fired = 0;
        r.LoadingStarted += () => fired++;

        r.BeginLoading("LRCLIB");

        Assert.Equal(1, fired);
    }

    [Fact]
    public void MarkSuccess_FiresLoadingSucceededEvent()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");
        var fired = 0;
        r.LoadingSucceeded += () => fired++;

        r.MarkSuccess();

        Assert.Equal(1, fired);
    }

    [Fact]
    public void MarkFailure_FiresLoadingFailedEvent()
    {
        var r = new LyricsStatusReporter();
        var fired = 0;
        r.LoadingFailed += () => fired++;

        r.MarkFailure("LRCLIB");

        Assert.Equal(1, fired);
    }

    [Fact]
    public void SetError_SetsTextAndFailureState()
    {
        var r = new LyricsStatusReporter();
        var fired = 0;
        r.LoadingFailed += () => fired++;
        r.SetError("Spotify 限流中");
        Assert.Equal("Spotify 限流中", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
        Assert.Equal(1, fired);
    }

    [Fact]
    public void SetInfo_SetsTextAndKeepsNoneStateAndFiresNoEvents()
    {
        var r = new LyricsStatusReporter();
        var startedFired = 0;
        var succeededFired = 0;
        var failedFired = 0;
        r.LoadingStarted += () => startedFired++;
        r.LoadingSucceeded += () => succeededFired++;
        r.LoadingFailed += () => failedFired++;

        r.SetInfo("已连接 Spotify");
        Assert.Equal("已连接 Spotify", r.StatusText);
        Assert.Equal(LyricsStatusState.None, r.StatusState);
        Assert.Equal(0, startedFired);
        Assert.Equal(0, succeededFired);
        Assert.Equal(0, failedFired);
    }

    [Fact]
    public void SetInfo_AfterLoadingFailure_StaysInNoneAndPreservesText()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("LRCLIB");
        r.SetInfo("已连接 Spotify");
        Assert.Equal("已连接 Spotify", r.StatusText);
        Assert.Equal(LyricsStatusState.None, r.StatusState);
    }

    [Fact]
    public void Implements_INotifyPropertyChanged()
    {
        Assert.IsAssignableFrom<INotifyPropertyChanged>(new LyricsStatusReporter());
    }

    [Fact]
    public void BeginLoading_RaisesPropertyChangedForTextAndState()
    {
        var r = new LyricsStatusReporter();
        var raised = new List<string?>();
        ((INotifyPropertyChanged)r).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        r.BeginLoading("LRCLIB");

        Assert.Contains(nameof(LyricsStatusReporter.StatusText), raised);
        Assert.Contains(nameof(LyricsStatusReporter.StatusState), raised);
    }

    [Fact]
    public void MarkSuccess_RaisesPropertyChangedForStateOnly()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");

        var raised = new List<string?>();
        ((INotifyPropertyChanged)r).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        r.MarkSuccess();

        Assert.Contains(nameof(LyricsStatusReporter.StatusState), raised);
        Assert.DoesNotContain(nameof(LyricsStatusReporter.StatusText), raised);
    }

    [Fact]
    public void MarkFailure_RaisesPropertyChangedForTextAndState()
    {
        var r = new LyricsStatusReporter();
        var raised = new List<string?>();
        ((INotifyPropertyChanged)r).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        r.MarkFailure("LRCLIB");

        Assert.Contains(nameof(LyricsStatusReporter.StatusText), raised);
        Assert.Contains(nameof(LyricsStatusReporter.StatusState), raised);
    }

    [Fact]
    public void Clear_RaisesPropertyChangedForTextAndState()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("LRCLIB");
        var raised = new List<string?>();
        ((INotifyPropertyChanged)r).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        r.Clear();

        Assert.Contains(nameof(LyricsStatusReporter.StatusText), raised);
        Assert.Contains(nameof(LyricsStatusReporter.StatusState), raised);
    }

    [Fact]
    public void SetInfo_RaisesPropertyChangedForTextAndState()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("LRCLIB");  // 先进入 Failure 态，这样 SetInfo 会改 State
        var raised = new List<string?>();
        ((INotifyPropertyChanged)r).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        r.SetInfo("已连接 Spotify");

        Assert.Contains(nameof(LyricsStatusReporter.StatusText), raised);
        Assert.Contains(nameof(LyricsStatusReporter.StatusState), raised);
    }

    [Fact]
    public void SetError_RaisesPropertyChangedForTextAndState()
    {
        var r = new LyricsStatusReporter();
        var raised = new List<string?>();
        ((INotifyPropertyChanged)r).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        r.SetError("Spotify 限流中");

        Assert.Contains(nameof(LyricsStatusReporter.StatusText), raised);
        Assert.Contains(nameof(LyricsStatusReporter.StatusState), raised);
    }
}