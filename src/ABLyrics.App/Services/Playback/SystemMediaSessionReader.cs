using Windows.Foundation;
using Windows.Media.Control;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// WinRT 实现：读取系统媒体传输控件（SMTC）会话。
/// 注意：GetTimelineProperties / GetPlaybackInfo 是同步属性，非 async。
/// </summary>
internal sealed class SystemMediaSessionReader : ISystemMediaSessionReader
{
    private readonly GlobalSystemMediaTransportControlsSessionManager _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private bool _watching;

    public event EventHandler<SystemMediaSessionSnapshot>? SessionChanged;

    public SystemMediaSessionReader()
    {
        _manager = RequestManagerSync();
    }

    private static GlobalSystemMediaTransportControlsSessionManager RequestManagerSync()
    {
        var tcs = new TaskCompletionSource<GlobalSystemMediaTransportControlsSessionManager>();
        _ = Task.Run(async () =>
        {
            try { tcs.SetResult(await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task.GetAwaiter().GetResult();
    }

    public async Task<SystemMediaSessionSnapshot> ReadCurrentSessionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // 铁律：每次重新取当前会话，不缓存
            var session = _manager.GetCurrentSession();
            var sessionMissing = session is null;
            if (sessionMissing) return SystemMediaSessionSnapshot.Empty;

            var timeline = session!.GetTimelineProperties();
            // 必须 await：TryGetMediaPropertiesAsync 是 WinRT 异步操作，
            // 调用后立即检查 Status 几乎总是 Started（尤其轮询线程上），
            // 会导致 media=null → TrackTitle 空 → HasTrack=false → 永远返回 null。
            var media = await session.TryGetMediaPropertiesAsync().AsTask(cancellationToken)
                .ConfigureAwait(false);
            var playback = session.GetPlaybackInfo();

            var snapshot = new SystemMediaSessionSnapshot(
                PositionMs: (long)timeline.Position.TotalMilliseconds,
                DurationMs: (int)timeline.EndTime.TotalMilliseconds,
                IsPlaying: playback.PlaybackStatus
                    == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                LastUpdatedAt: timeline.LastUpdatedTime,
                ArtistName: media?.Artist ?? string.Empty,
                TrackTitle: media?.Title ?? string.Empty,
                AlbumTitle: media?.AlbumTitle ?? string.Empty,
                AppId: session.SourceAppUserModelId ?? string.Empty);

            return snapshot;
        }
        catch (OperationCanceledException) { throw; }
        catch { return SystemMediaSessionSnapshot.Empty; }
    }

    /// <summary>幂等：已监听则直接返回。</summary>
    public void StartWatching()
    {
        if (_watching) return;
        _watching = true;

        AttachToCurrentSession();
        _manager.CurrentSessionChanged += OnCurrentSessionChanged;
    }

    public void StopWatching()
    {
        if (!_watching) return;
        _watching = false;

        DetachCurrentSession();
        _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
    }

    private void AttachToCurrentSession()
    {
        _session = _manager.GetCurrentSession();
        if (_session is null) return;

        _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
        _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
    }

    private void DetachCurrentSession()
    {
        if (_session is null) return;
        try
        {
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        }
        catch { }
        _session = null;
    }

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        // 切会话：先摘旧、再挂新
        DetachCurrentSession();
        AttachToCurrentSession();
        RaiseAsync();
    }

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => RaiseAsync();

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        => RaiseAsync();

    private void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => RaiseAsync();

    private void RaiseAsync()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var snap = await ReadCurrentSessionAsync(CancellationToken.None).ConfigureAwait(false);
                SessionChanged?.Invoke(this, snap);
            }
            catch { }
        });
    }
}
