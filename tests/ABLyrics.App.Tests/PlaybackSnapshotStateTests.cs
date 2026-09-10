using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>
/// PlaybackSnapshotState 快照状态对象测试。
/// 验证轮询线程写、UI 插值线程读的状态封装，以及插值公式与
/// PlaybackCoordinator 原实现语义一致（含 SyncOffset 与 clamp 钳制）。
/// </summary>
public class PlaybackSnapshotStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReadIsPlaying_ReturnsLastSampledValue()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 5000, T0);
        Assert.True(s.ReadIsPlaying());

        s.UpdateSample(false, 5000, T0.AddSeconds(1));
        Assert.False(s.ReadIsPlaying());
    }

    [Fact]
    public void UpdateSample_StoresProgress_Playing_InterpolatesForward()
    {
        var s = new PlaybackSnapshotState();
        const long progress = 10_000;
        const long syncOffset = 150;
        const long clamp = 3200;

        s.UpdateSample(true, progress, T0);

        // 播放中：progress + clamp(age) - syncOffset
        Assert.Equal(progress + 100 - syncOffset, s.GetInterpolatedProgressMs(100, syncOffset, clamp));
    }

    [Fact]
    public void UpdateSample_NotPlaying_DoesNotInterpolate()
    {
        var s = new PlaybackSnapshotState();
        const long progress = 20_000;
        const long syncOffset = 150;
        const long clamp = 3200;

        s.UpdateSample(false, progress, T0);

        // 非播放：Math.Max(0, progress - syncOffset)
        Assert.Equal(progress - syncOffset, s.GetInterpolatedProgressMs(5000, syncOffset, clamp));
    }

    [Fact]
    public void NotPlaying_NearZero_ClampsToZero()
    {
        var s = new PlaybackSnapshotState();
        const long syncOffset = 150;
        s.UpdateSample(false, 100, T0);
        Assert.Equal(0, s.GetInterpolatedProgressMs(0, syncOffset, 3200));
    }

    [Fact]
    public void Playing_ExceedsClamp_CapsInterpolation()
    {
        var s = new PlaybackSnapshotState();
        const long progress = 10_000;
        const long syncOffset = 150;
        const long clamp = 3200;

        s.UpdateSample(true, progress, T0);
        // elapsed 远超 clamp → clamped = clamp
        Assert.Equal(progress + clamp - syncOffset, s.GetInterpolatedProgressMs(50_000, syncOffset, clamp));
    }

    [Fact]
    public void GetLastSampleAgeMs_ComputesSinceSample()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 0, T0);
        Assert.Equal(2500, s.GetLastSampleAgeMs(T0.AddMilliseconds(2500)));
    }
}
