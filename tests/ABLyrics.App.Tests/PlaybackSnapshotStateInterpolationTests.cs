using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

public class PlaybackSnapshotStateInterpolationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Playing_AdvancesFromLastUpdatedTime()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(isPlaying: true, progressMs: 1000, sampledAt: T0, lastUpdatedAt: T0);
        Assert.Equal(4500, s.GetInterpolatedProgressMs(T0.AddMilliseconds(3500), 0));
    }

    [Fact]
    public void Playing_StartsFromLastUpdatedTime_NotSampledAt()
    {
        // 关键：数据采集时刻比采样时刻早 2 秒 -> 应从 2 秒前起算
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0.AddSeconds(-2));
        // now - 采集时刻 = 2s + 1.5s = 3.5s
        Assert.Equal(1000 + 3500, s.GetInterpolatedProgressMs(T0.AddMilliseconds(1500), 0));
    }

    [Fact]
    public void Paused_ReturnsAnchorPosition()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(false, 1000, T0, T0);
        Assert.Equal(1000, s.GetInterpolatedProgressMs(T0.AddSeconds(10), 0));
    }

    [Fact]
    public void Playing_DoesNotClampAt3200ms()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(1000 + 4500, s.GetInterpolatedProgressMs(T0.AddMilliseconds(4500), 0));
        Assert.Equal(1000 + 7000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(7000), 0));
    }

    [Fact]
    public void Playing_StaleOver8s_FreezesAtCeiling()
    {
        // 超过 8 秒无新数据 → 冻结在推算上限（锚点 + 8s），不继续累加、也不回退
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(1000 + 8000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(8500), 0));
        Assert.Equal(1000 + 8000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(30000), 0));
    }

    [Fact]
    public void Stale_DoesNotRegressProgress()
    {
        // 回归测试：时间前进时进度绝不能后退（曾在 8s 边界倒退 8000ms）
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);

        var at8s = s.GetInterpolatedProgressMs(T0.AddMilliseconds(8000), 0);
        var at8001 = s.GetInterpolatedProgressMs(T0.AddMilliseconds(8001), 0);
        var at10s = s.GetInterpolatedProgressMs(T0.AddMilliseconds(10000), 0);

        Assert.True(at8001 >= at8s, $"progress regressed: at8s={at8s}, at8001={at8001}");
        Assert.True(at10s >= at8001, $"progress regressed: at8001={at8001}, at10s={at10s}");
    }

    [Fact]
    public void Playing_AtExactly8s_StillAdvances()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(1000 + 8000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(8000), 0));
    }

    [Fact]
    public void Stale_ThenNewSample_Resumes()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        var t1 = T0.AddSeconds(10);
        s.UpdateSample(true, 11000, t1, t1);
        Assert.Equal(11000 + 2000, s.GetInterpolatedProgressMs(t1.AddMilliseconds(2000), 0));
    }

    [Fact]
    public void SyncOffset_IsSubtracted()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(4500 - 150, s.GetInterpolatedProgressMs(T0.AddMilliseconds(3500), 150));
    }

    [Fact]
    public void Progress_NeverNegative()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(false, 100, T0, T0);
        Assert.Equal(0, s.GetInterpolatedProgressMs(T0, 500));
    }

    [Fact]
    public void ClockSkew_NegativeElapsed_ClampsToAnchor()
    {
        // 系统时钟回拨导致 elapsed 为负时，不应倒退
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 5000, T0, T0);
        Assert.Equal(5000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(-1000), 0));
    }
}
