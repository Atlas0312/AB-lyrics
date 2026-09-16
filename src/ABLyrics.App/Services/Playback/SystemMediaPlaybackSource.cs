using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// SMTC 播放源（IPlaybackSource 实现）。
/// 进度信息来自本地 SMTC 读取，不产生网络请求。
/// </summary>
/// <remarks>
/// 设计边界（明确不做的事）：
/// <list type="bullet">
/// <item>
/// <b>不做 LastUpdatedAt 兜底</b>：本类原样透传 SMTC 采集时刻；若 SMTC 给出
/// <c>default(DateTimeOffset)</c>，如何降级由 <c>PlaybackCoordinator.ApplySnapshotAsync</c>
/// 统一负责（Task 14）。避免多处实现同一策略产生分歧。
/// </item>
/// <item>
/// <b>不做并发串行化</b>：事件仅投递结果，顺序与并发保护由 coordinator 侧统一入口负责。
/// </item>
/// <item>
/// <b>不含元数据增强器</b>：<c>ISpotifyTrackMetadataEnricher</c> 在 Task 10 才引入，
/// 构造参数与增强逻辑在 Task 13/14 接入；纯 SMTC 路径不依赖它。
/// </item>
/// </list>
/// </remarks>
internal sealed class SystemMediaPlaybackSource : IPlaybackSource
{
    private readonly ISystemMediaSessionReader _reader;
    private bool _watching;

    public SystemMediaPlaybackSource(ISystemMediaSessionReader reader)
    {
        _reader = reader;
    }

    public string Id => "SystemMedia";
    public string DisplayName => "System Media";
    public bool IsAvailable => true;
    public bool IsConnected { get; private set; }

    public event Action<PlaybackState?>? SnapshotChanged;

    public event Action<string>? AuthenticationFailed
    {
        add { /* SystemMedia 无需认证；保留接口兼容性 */ }
        remove { }
    }

    public Task<bool> TryRestoreSessionAsync(CancellationToken cancellationToken = default)
    {
        StartWatchingInternal();
        return Task.FromResult(true);
    }

    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        StartWatchingInternal();
        return Task.CompletedTask;
    }

    public void Disconnect()
    {
        if (_watching)
        {
            _reader.SessionChanged -= OnReaderSessionChanged;
            _reader.StopWatching();
            _watching = false;
        }
        IsConnected = false;
    }

    public async Task<PlaybackState?> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var session = await _reader.ReadCurrentSessionAsync(cancellationToken).ConfigureAwait(false);
        return ToPlaybackState(session);
    }

    /// <summary>订阅收敛到此处，保证幂等。</summary>
    private void StartWatchingInternal()
    {
        if (_watching)
        {
            IsConnected = true;
            return;
        }

        _reader.StartWatching();
        _reader.SessionChanged += OnReaderSessionChanged;
        _watching = true;
        IsConnected = true;
    }

    private static PlaybackState? ToPlaybackState(SystemMediaSessionSnapshot session)
    {
        if (!session.HasTrack) return null;

        var track = new TrackInfo
        {
            Id = SmtcTrackKey.Compose(session.AppId, session.TrackTitle!, session.ArtistName ?? ""),
            Name = session.TrackTitle!,
            Artist = session.ArtistName ?? string.Empty,
            Album = session.AlbumTitle ?? string.Empty,
            DurationMs = session.DurationMs,
        };

        return new PlaybackState
        {
            Track = track,
            ProgressMs = session.PositionMs,
            IsPlaying = session.IsPlaying,
            LastUpdatedAt = session.LastUpdatedAt,
        };
    }

    private void OnReaderSessionChanged(object? sender, SystemMediaSessionSnapshot session)
    {
        // 事件只投递结果；顺序由 coordinator 侧统一串行化
        SnapshotChanged?.Invoke(ToPlaybackState(session));
    }
}
