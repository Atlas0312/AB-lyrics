using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services;
using ABLyrics.App.Services.Lyrics;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>
/// 回归测试：「连接播放源后完全读不到播放状态」。
/// 根因：设置窗直接调 <see cref="IPlaybackSource.ConnectAsync"/>（只做鉴权），
/// 完全绕过了 <see cref="PlaybackCoordinator"/>，轮询定时器从未启动 → 永不拉取播放快照。
/// 修复要求：Coordinator 提供「连接 + 启动轮询」的唯一入口，并保证连接后立即开始轮询。
/// </summary>
public class PlaybackCoordinatorConnectTests
{
    private sealed class FakeSource : IPlaybackSource
    {
        public string Id { get; }
        public string DisplayName { get; }
        public bool IsAvailable { get; set; } = true;
        public bool IsConnected { get; set; }
        public bool ConnectShouldThrow { get; set; }
        public int ConnectCalls { get; private set; }
        public PlaybackState? NextSnapshot { get; set; }

        public FakeSource(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            ConnectCalls++;
            if (ConnectShouldThrow) throw new InvalidOperationException("boom");
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task<bool> TryRestoreSessionAsync(CancellationToken cancellationToken = default)
        {
            if (!IsAvailable) return Task.FromResult(false);
            IsConnected = true;
            return Task.FromResult(true);
        }

        public void Disconnect() => IsConnected = false;

        public Task<PlaybackState?> GetSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(NextSnapshot);

        public event Action<PlaybackState?>? SnapshotChanged;
#pragma warning disable CS0067
        public event Action<string>? AuthenticationFailed;
#pragma warning restore CS0067
    }

    private sealed class FakeLyricsService : ILyricsService
    {
        public IReadOnlyList<string> AvailableSources => new[] { "LRCLIB" };
        public Task<LyricsCandidate?> FetchLyricsAsync(TrackInfo track, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
        public Task<LyricsCandidate?> FetchFromSourceAsync(TrackInfo track, string source, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
        public Task<LyricsCandidate?> FetchCandidateAsync(TrackInfo track, CandidateOrigin origin, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
    }

    private static PlaybackCoordinator BuildCoordinator(PlaybackSourceRegistry registry, string initialId)
    {
        return new PlaybackCoordinator(
            registry,
            initialId,
            new FakeLyricsService(),
            new LyricsBehaviorService(new LyricsBehaviorSettings()),
            new DisplaySettingsService(new DisplayStyleSettings()));
    }

    /// <summary>
    /// 演示旧缺陷：直接调 <see cref="IPlaybackSource.ConnectAsync"/>（设置窗旧写法）
    /// 即使鉴权成功，Coordinator 的轮询定时器也保持停止 → 完全读不到播放状态。
    /// 这个测试锁定「source.ConnectAsync 不等于开始轮询」这一契约，防止退回旧路径。
    /// </summary>
    [Fact]
    public void RawSourceConnect_DoesNotStartPolling()
    {
        var registry = new PlaybackSourceRegistry();
        var source = new FakeSource("Spotify", "Spotify");
        registry.Register(source);
        var coordinator = BuildCoordinator(registry, "Spotify");

        // 模拟设置窗旧写法：直接连接 source，鉴权成功但轮询没启动。
        source.ConnectAsync().GetAwaiter().GetResult();

        Assert.True(source.IsConnected);
        Assert.False(coordinator.IsRunning, "直接连 source 不应被视为已开始轮询（旧缺陷根因）。");
    }

    /// <summary>
    /// 修复契约：Coordinator 提供「连接 + 启动轮询」唯一入口，调用后必须立即开始轮询。
    /// </summary>
    [Fact]
    public void ConnectActiveSource_ConnectsAndStartsPolling()
    {
        var registry = new PlaybackSourceRegistry();
        var source = new FakeSource("Spotify", "Spotify");
        registry.Register(source);
        var coordinator = BuildCoordinator(registry, "Spotify");

        var connected = coordinator.ConnectActiveSourceAsync().GetAwaiter().GetResult();

        Assert.True(connected);
        Assert.True(source.IsConnected);
        Assert.True(coordinator.IsRunning, "Coordinator 连接入口必须启动轮询，否则读不到播放状态。");
    }

    /// <summary>
    /// 连接失败（source 抛异常）时不得启动轮询，并返回 false。
    /// </summary>
    [Fact]
    public void ConnectActiveSource_WhenConnectThrows_DoesNotStartPolling()
    {
        var registry = new PlaybackSourceRegistry();
        var source = new FakeSource("Spotify", "Spotify") { ConnectShouldThrow = true };
        registry.Register(source);
        var coordinator = BuildCoordinator(registry, "Spotify");

        var connected = coordinator.ConnectActiveSourceAsync().GetAwaiter().GetResult();

        Assert.False(connected);
        Assert.False(source.IsConnected);
        Assert.False(coordinator.IsRunning);
    }

    /// <summary>
    /// 未配置播放来源时，连接入口应优雅返回 false，不抛异常。
    /// </summary>
    [Fact]
    public void ConnectActiveSource_WhenNoActiveSource_ReturnsFalseGracefully()
    {
        var registry = new PlaybackSourceRegistry();
        // 注册了一个 source，但把 initialId 指向不存在的 id → ActivePlaybackSource 为 null。
        registry.Register(new FakeSource("Spotify", "Spotify"));
        var coordinator = BuildCoordinator(registry, "NonExistent");

        Assert.Null(coordinator.ActivePlaybackSource);
        var connected = coordinator.ConnectActiveSourceAsync().GetAwaiter().GetResult();

        Assert.False(connected);
        Assert.False(coordinator.IsRunning);
    }
}
