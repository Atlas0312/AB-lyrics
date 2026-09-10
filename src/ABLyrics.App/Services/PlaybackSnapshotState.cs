namespace ABLyrics.App.Services;

/// <summary>
/// 播放进度/播放中状态快照，自带锁封闭跨线程读写。
/// 轮询线程（System.Timers.Timer）写、UI 插值线程（DispatcherTimer）读。
/// 铁律：本类内获取状态/更新样本绝不触发 UI 事件或阻塞回调，事件一律由调用方在锁外触发。
/// </summary>
public sealed class PlaybackSnapshotState
{
    private readonly object _lock = new();

    private bool _isPlaying;
    private long _lastProgressMs;
    private DateTimeOffset _lastSampleAt = DateTimeOffset.UtcNow;

    /// <summary>更新一次采样（轮询线程调用）。</summary>
    public void UpdateSample(bool isPlaying, long progressMs, DateTimeOffset now)
    {
        lock (_lock)
        {
            _isPlaying = isPlaying;
            _lastProgressMs = progressMs;
            _lastSampleAt = now;
        }
    }

    /// <summary>
    /// 仅将状态置为停止（失联重置语义）：保留最近进度与采样时刻，只更新播放态。
    /// 与 PlaybackCoordinator 原失联分支语义一致（只改 _isPlaying）。
    /// </summary>
    public void UpdateStopped()
    {
        lock (_lock) { _isPlaying = false; }
    }

    /// <summary>读取当前播放中状态。返回变化前值由调用方在锁外判等并触发事件。</summary>
    public bool ReadIsPlaying()
    {
        lock (_lock) { return _isPlaying; }
    }

    /// <summary>读取最近一次采样进度（诊断/转储用）。</summary>
    public long ReadLastProgressMs()
    {
        lock (_lock) { return _lastProgressMs; }
    }

    /// <summary>读取最近一次采样距今的毫秒数（轮询/诊断线程调用）。</summary>
    public long GetLastSampleAgeMs(DateTimeOffset now)
    {
        lock (_lock) { return (long)(now - _lastSampleAt).TotalMilliseconds; }
    }

    /// <summary>
    /// 基于最近采样与插值公式计算当前进度（UI 插值线程调用）。
    /// 语义与 PlaybackCoordinator 原实现一致：非播放不动（clamp 到 0），
    /// 播放时按 elapsed 插值并用 clamp 钳制上限（应对 HTTP 抖动导致的 Poll 稀疏）。
    /// </summary>
    /// <param name="elapsedSinceSampleMs">距最近采样的毫秒数（由调用方传入 UtcNow 差值）。</param>
    /// <param name="syncOffsetMs">同步偏移（通常 150ms，UI 配置值，非并发热点）。</param>
    /// <param name="interpolationClampMs">插值钳制上限（原 PollIntervalMs*4）。</param>
    public long GetInterpolatedProgressMs(long elapsedSinceSampleMs, long syncOffsetMs, long interpolationClampMs)
    {
        lock (_lock)
        {
            if (!_isPlaying)
            {
                return Math.Max(0, _lastProgressMs - syncOffsetMs);
            }

            var clamped = Math.Min(elapsedSinceSampleMs, interpolationClampMs);
            return _lastProgressMs + clamped - syncOffsetMs;
        }
    }
}
