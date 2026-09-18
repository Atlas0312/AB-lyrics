using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services.Spotify;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// 【已退出播放来源角色，保留作回滚参考，勿再注册】
/// <para>
/// 自 SMTC 主源改造后，<see cref="SystemMediaPlaybackSource"/> 是唯一
/// <see cref="IPlaybackSource"/> 实现：进度来自本地系统媒体读取，不依赖网络。
/// 本类原以 Spotify Web API 轮询当前播放作为来源，存在两个问题：
/// 800ms 一次的高频 API 请求、以及进度精度受 API 采样粒度限制。
/// </para>
/// <para>
/// Spotify 的角色已降级为「可选元数据增强」，见
/// <c>SpotifyTrackMetadataEnricher</c>（补充精确曲目 ID / ISRC）。
/// </para>
/// <para>
/// 保留原因：万一 SMTC 路径需要回退，本实现可直接重新接入
/// <c>PlaybackSourceRegistry</c>。若确认不再需要，可整体删除本文件。
/// </para>
/// </summary>
public sealed class SpotifyPlaybackSource : IPlaybackSource
{
    private readonly ISpotifyAuthService _authService;
    private readonly ISpotifyPlaybackService _playbackService;
    private readonly SpotifySettings _settings;

    public SpotifyPlaybackSource(
        ISpotifyAuthService authService,
        ISpotifyPlaybackService playbackService,
        AppSettings settings)
    {
        _authService = authService;
        _playbackService = playbackService;
        _settings = settings.Spotify;
    }

    public string Id => "Spotify";
    public string DisplayName => "Spotify";

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_settings.ClientId);

    public bool IsConnected => _authService.IsAuthenticated;

    public Task<bool> TryRestoreSessionAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
        {
            return Task.FromResult(false);
        }

        return _authService.TryRestoreSessionAsync(cancellationToken);
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException("请在 appsettings.json 中配置 Spotify ClientId。");
        }
        await _authService.EnsureAuthenticatedAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Disconnect() => _authService.Logout();

    public Task<PlaybackState?> GetSnapshotAsync(CancellationToken cancellationToken = default)
        => _playbackService.GetCurrentPlaybackAsync(cancellationToken);

    public event Action<PlaybackState?>? SnapshotChanged
    {
        add { /* Spotify: no push channel yet */ }
        remove { /* no-op */ }
    }

    public event Action<string>? AuthenticationFailed
    {
        add { _authService.AuthenticationFailed += value; }
        remove { _authService.AuthenticationFailed -= value; }
    }
}
