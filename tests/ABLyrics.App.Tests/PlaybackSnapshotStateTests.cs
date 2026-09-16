using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>
/// PlaybackSnapshotState 快照状态对象测试。
/// 验证轮询线程写、UI 插值线程读的状态封装。
/// 注：插值以 SMTC 的 LastUpdatedTime 为起算点，详见 InterpolationTests。
/// </summary>
public class PlaybackSnapshotStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReadIsPlaying_ReturnsLastSampledValue()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 5000, T0, T0);
        Assert.True(s.ReadIsPlaying());

        var t1 = T0.AddSeconds(1);
        s.UpdateSample(false, 5000, t1, t1);
        Assert.False(s.ReadIsPlaying());
    }

    [Fact]
    public void UpdateSample_StoresProgress_Playing_InterpolatesForward()
    {
        var s = new PlaybackSnapshotState();
        const long progress = 10_000;
        const long syncOffset = 150;

        s.UpdateSample(true, progress, T0, T0);

        Assert.Equal(progress + 100 - syncOffset,
            s.GetInterpolatedProgressMs(T0.AddMilliseconds(100), syncOffset));
    }

    [Fact]
    public void UpdateSample_NotPlaying_DoesNotInterpolate()
    {
        var s = new PlaybackSnapshotState();
        const long progress = 20_000;
        const long syncOffset = 150;

        s.UpdateSample(false, progress, T0, T0);

        Assert.Equal(progress - syncOffset, s.GetInterpolatedProgressMs(T0.AddSeconds(5), syncOffset));
    }

    [Fact]
    public void NotPlaying_NearZero_ClampsToZero()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(false, 100, T0, T0);
        Assert.Equal(0, s.GetInterpolatedProgressMs(T0, 150));
    }

    [Fact]
    public void GetLastSampleAgeMs_ComputesSinceSample()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 0, T0, T0);
        Assert.Equal(2500, s.GetLastSampleAgeMs(T0.AddMilliseconds(2500)));
    }

    [Fact]
    public void UpdateStopped_KeepsProgress_OnlyFlipsPlaying()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 7000, T0, T0);
        s.UpdateStopped();
        Assert.False(s.ReadIsPlaying());
        Assert.Equal(7000, s.ReadLastProgressMs());
    }
}
