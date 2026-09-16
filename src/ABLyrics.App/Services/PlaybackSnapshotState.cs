namespace ABLyrics.App.Services;

/// <summary>
/// 播放进度快照。封装跨线程读写锁。
/// 铁律：本类内绝不触发 UI 事件或阻塞回调；事件一律由调用方在锁外触发。
/// </summary>
public sealed class PlaybackSnapshotState
{
    /// <summary>数据超过此时长未刷新，则停止推算，冻结在推算上限（锚点 + 此时长）。
    /// 依据：实测 SMTC 约 4.5 秒报一次，8 秒留一次轮询周期余量。</summary>
    public const long MaxTrustedStalenessMs = 8000;

    private readonly object _lock = new();

    private bool _isPlaying;
    private long _lastProgressMs;
    private DateTimeOffset _lastUpdatedAt = DateTimeOffset.UtcNow;

    /// <summary>
    /// 更新一次采样。
    /// </summary>
    /// <param name="isPlaying">是否在播放。</param>
    /// <param name="progressMs">SMTC 给出的位置。</param>
    /// <param name="sampledAt">本次采样的本机时刻（诊断用）。</param>
    /// <param name="lastUpdatedAt">SMTC 数据的采集时刻（推算起算点，关键）。</param>
    public void UpdateSample(bool isPlaying, long progressMs, DateTimeOffset sampledAt, DateTimeOffset lastUpdatedAt)
    {
        lock (_lock)
        {
            _isPlaying = isPlaying;
            _lastProgressMs = progressMs;
            _lastUpdatedAt = lastUpdatedAt;
        }
    }

    /// <summary>失联重置：保留位置，仅把播放态置 false。</summary>
    public void UpdateStopped()
    {
        lock (_lock) { _isPlaying = false; }
    }

    public bool ReadIsPlaying()
    {
        lock (_lock) { return _isPlaying; }
    }

    public long ReadLastProgressMs()
    {
        lock (_lock) { return _lastProgressMs; }
    }

    /// <summary>距离「数据采集时刻」过去了多久（诊断用）。</summary>
    public long GetLastSampleAgeMs(DateTimeOffset now)
    {
        lock (_lock) { return (long)(now - _lastUpdatedAt).TotalMilliseconds; }
    }

    /// <summary>
    /// 推算当前进度：位置 + (现在 − 数据采集时刻)。
    /// 暂停不动；超过 8 秒无新数据则冻结在推算上限（锚点 + 8s）。
    /// </summary>
    public long GetInterpolatedProgressMs(DateTimeOffset now, long syncOffsetMs)
    {
        lock (_lock)
        {
            if (!_isPlaying)
            {
                return Math.Max(0, _lastProgressMs - syncOffsetMs);
            }

            var elapsed = (long)(now - _lastUpdatedAt).TotalMilliseconds;

            // 系统时钟回拨导致 elapsed 为负时，不应倒退。
            if (elapsed < 0) elapsed = 0;

            // 陈旧保护：数据失联过久则冻结在推算上限（锚点 + 8s），
            // 既不继续累加（假数据），也绝不回退（那会造成进度条倒退）。
            var trusted = Math.Min(elapsed, MaxTrustedStalenessMs);

            return Math.Max(0, _lastProgressMs + trusted - syncOffsetMs);
        }
    }
}
