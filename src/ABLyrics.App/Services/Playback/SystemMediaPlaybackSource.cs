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
/// <b>元数据增强器为可选注入</b>：构造时可传入 <c>ISpotifyTrackMetadataEnricher</c>；
/// 传入且成功时用增强结果合并元数据（ISRC / <see cref="TrackInfo.SpotifyId"/> 等），
/// 但 <see cref="TrackInfo.Id"/> 始终保留 SMTC 合成 ID（换歌检测的稳定标识）——
/// 增强结果时有时无不得引起 Id 变化。
/// 返回 null 或抛异常时静默回退到 SMTC 元数据。
/// 不传（null）时行为与引入增强器前完全一致。
/// </item>
/// </list>
/// </remarks>
internal sealed class SystemMediaPlaybackSource : IPlaybackSource
{
    private readonly ISystemMediaSessionReader _reader;
    private readonly ISpotifyTrackMetadataEnricher? _enricher;
    private bool _watching;

    public SystemMediaPlaybackSource(
        ISystemMediaSessionReader reader,
        ISpotifyTrackMetadataEnricher? enricher = null)
    {
        _reader = reader;
        _enricher = enricher;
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
        return await ToPlaybackStateAsync(session, cancellationToken).ConfigureAwait(false);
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

    private async Task<PlaybackState?> ToPlaybackStateAsync(
        SystemMediaSessionSnapshot session, CancellationToken cancellationToken)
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

        if (_enricher is not null)
        {
            try
            {
                var enriched = await _enricher
                    .TryEnrichAsync(track, session.AppId, cancellationToken)
                    .ConfigureAwait(false);
                if (enriched is not null)
                {
                    // 只合并元数据：Id 恒为 SMTC 合成 ID（换歌检测的稳定标识），
                    // 增强结果只能是时有时无的补充，不能反过来改变 Id
                    // （否则换歌瞬间 API 未追上就会造成 Id 横跳 → 误判换歌 → 重复拉歌词）。
                    // 增强器若把真实 ID 放在 Id 上（旧约定/自定义实现），则搬迁到 SpotifyId。
                    track = new TrackInfo
                    {
                        Id = track.Id,
                        SpotifyId = enriched.SpotifyId
                                    ?? (string.Equals(enriched.Id, track.Id, StringComparison.Ordinal)
                                        ? null
                                        : enriched.Id),
                        Name = enriched.Name,
                        Artist = enriched.Artist,
                        Album = enriched.Album,
                        DurationMs = enriched.DurationMs,
                        Isrc = enriched.Isrc,
                    };
                }
            }
            catch
            {
                // 增强失败 → 保留 SMTC 元数据（静默）
            }
        }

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
        _ = RaiseAsync(session);
    }

    private async Task RaiseAsync(SystemMediaSessionSnapshot session)
    {
        try
        {
            var state = await ToPlaybackStateAsync(session, CancellationToken.None).ConfigureAwait(false);
            SnapshotChanged?.Invoke(state);
        }
        catch
        {
            // 事件路径异常不外抛
        }
    }
}
