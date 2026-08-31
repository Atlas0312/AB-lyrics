using System.ComponentModel;
using System.Runtime.CompilerServices;
using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services.Lyrics;
using ABLyrics.App.Services.Playback;
using Lyricify.Lyrics.Parsers;

namespace ABLyrics.App.Services;

public sealed class PlaybackCoordinator : INotifyPropertyChanged, IDisposable
{
    private const int PollIntervalMs = 800;

    private readonly PlaybackSourceRegistry _registry;
    private readonly ILyricsService _lyricsService;
    private readonly LyricsBehaviorService _lyricsBehavior;
    private readonly LyricsSyncEngine _syncEngine = new();
    private readonly TrackInfoLayoutState _trackInfoLayout = new();
    private readonly System.Timers.Timer _timer;
    private readonly HashSet<string> _localPromptedTrackIds = new();
    private readonly object _localPromptLock = new();
    //
    // 播放/进度/歌词帧共享状态锁：
    // 保护「跨线程读写」的快照字段（_isPlaying/_lastProgressMs/_lastSampleAt）与歌词引擎（_syncEngine）。
    // 轮询线程（System.Timers.Timer）写、UI 插值线程（DispatcherTimer）读。
    // 铁律：临界区内绝不能触发会阻塞 UI 的事件（如 SetField→PropertyChanged→Dispatcher.Invoke），
    // 否则轮询线程持锁等 UI、UI 等锁 → 死锁。事件一律在锁外触发。
    private readonly object _stateLock = new();
    private readonly ILyricsSearchService _searchService;
    private readonly LyricsOverrideStore _overrideStore;
    private readonly Dictionary<string, CandidateOrigin> _overrides;
    private LyricsCandidate? _overrideCandidate;

    private IPlaybackSource? _activePlaybackSource;
    private string _lyricsActiveSource = string.Empty;
    private readonly LyricsStatusReporter _statusReporter = new();
    private string _trackTitle = string.Empty;
    private string _artistName = string.Empty;
    private string _currentLine = string.Empty;
    private string _previousLine = string.Empty;
    private string _nextLine = string.Empty;
    private string _lyricsSource = string.Empty;
    private bool _isLyricsActive;
    private bool _shouldCenterTrackInfo = true;

    private string? _loadedTrackId;
    private int _trackDurationMs;
    private string _trackAlbum = string.Empty;
    private long _lastProgressMs;
    private DateTimeOffset _lastSampleAt = DateTimeOffset.UtcNow;
    private bool _isPlaying;
    private int _pollInFlight;
    private DateTimeOffset _rateLimitedUntil = DateTimeOffset.MinValue;

    private int _syncOffsetMs = 150;

    public int SyncOffsetMs
    {
        get => _syncOffsetMs;
        set
        {
            var clamped = Math.Clamp(value, 0, 500);
            if (clamped == _syncOffsetMs) return;
            _syncOffsetMs = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SyncOffsetMs)));
            SyncOffsetRecorder.Record(_syncOffsetMs);
        }
    }

    public PlaybackCoordinator(
        PlaybackSourceRegistry registry,
        string initialSourceId,
        ILyricsService lyricsService,
        LyricsBehaviorService lyricsBehavior,
        DisplaySettingsService? displaySettings = null,
        ILyricsSearchService? searchService = null,
        LyricsOverrideStore? overrideStore = null)
    {
        _registry = registry;
        _lyricsService = lyricsService;
        _lyricsBehavior = lyricsBehavior;
        _searchService = searchService ?? new LyricsSearchService(App.Settings);
        _overrideStore = overrideStore ?? new LyricsOverrideStore();
        _overrides = _overrideStore.Load().ToDictionary(kv => kv.Key, kv => kv.Value);
        _activePlaybackSource = _registry.Get(initialSourceId);
        AttachActiveSourceEvents(_activePlaybackSource);

        _syncOffsetMs = Math.Clamp(displaySettings?.Current.SyncOffsetMs ?? 150, 0, 500);

        _statusReporter.LoadingStarted += () => StatusLoadingStarted?.Invoke();
        _statusReporter.LoadingSucceeded += () => StatusLoadingSucceeded?.Invoke();
        _statusReporter.LoadingFailed += () => StatusLoadingFailed?.Invoke();
        // reporter PropertyChanged 转发：让 XAML {Binding StatusText} 和
        // LyricsHostLifecycle.OnCoordinatorPropertyChanged 能感知到状态变化。
        _statusReporter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LyricsStatusReporter.StatusText))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            }
            else if (e.PropertyName is nameof(LyricsStatusReporter.StatusState))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusState)));
            }
        };

        _timer = new System.Timers.Timer(PollIntervalMs);
        _timer.Elapsed += async (_, _) => await PollAsync().ConfigureAwait(false);
        _timer.AutoReset = true;
    }

    /// <summary>
    /// 转发到 <see cref="LyricsStatusReporter"/>。外部读：UI 绑定；
    /// 写路径只能通过 <see cref="StatusReporter"/> 调用（BeginLoading/MarkSuccess/MarkFailure/Clear/SetError）。
    /// </summary>
    public string StatusText => _statusReporter.StatusText;

    /// <summary>暴露 reporter 供外部（LyricsHostLifecycle 等）调度 2 秒清空 / 读取状态。</summary>
    public LyricsStatusReporter StatusReporter => _statusReporter;

    /// <summary>当前歌词状态枚举（None/Loading/Success/Failure）。</summary>
    public LyricsStatusState StatusState => _statusReporter.StatusState;

    /// <summary>加载链路开始（reporter 已切到 Loading）。供 UI 启动自动清空倒计时。</summary>
    public event Action? StatusLoadingStarted;
    /// <summary>加载链路成功（reporter 已切到 Success，文本保留 2 秒）。</summary>
    public event Action? StatusLoadingSucceeded;
    /// <summary>加载链路失败（reporter 已切到 Failure，文本保留不自动清空）。</summary>
    public event Action? StatusLoadingFailed;

    public string TrackTitle
    {
        get => _trackTitle;
        private set => SetField(ref _trackTitle, value);
    }

    public string ArtistName
    {
        get => _artistName;
        private set => SetField(ref _artistName, value);
    }

    public string TrackAlbum => _trackAlbum;

    public string CurrentLine
    {
        get => _currentLine;
        private set => SetField(ref _currentLine, value);
    }

    public string PreviousLine
    {
        get => _previousLine;
        private set => SetField(ref _previousLine, value);
    }

    public string NextLine
    {
        get => _nextLine;
        private set => SetField(ref _nextLine, value);
    }

    public string LyricsSource
    {
        get => _lyricsSource;
        private set => SetField(ref _lyricsSource, value);
    }

    public bool IsLyricsActive
    {
        get => _isLyricsActive;
        private set => SetField(ref _isLyricsActive, value);
    }

    public bool ShouldCenterTrackInfo
    {
        get => _shouldCenterTrackInfo;
        private set => SetField(ref _shouldCenterTrackInfo, value);
    }

    public bool IsPlaying => _isPlaying;
    public IReadOnlyList<string> AvailableSources => _lyricsService.AvailableSources;
    public string? GetCurrentTrackId() => _loadedTrackId;

    /// <summary>当前正在使用的歌词候选（含原始 Synced/Plain 文本）。调试导出用。</summary>
    public LyricsCandidate? CurrentLyricsCandidate => _overrideCandidate;

    /// <summary>
    /// DEBUG：导出同步排查用的完整快照（曲目 / 进度 / 偏移 / 来源链接 / 时间轴 / 原文）。
    /// 无歌词时返回 null。
    /// </summary>
    public string? TryBuildLyricsDebugDump()
    {
        var candidate = _overrideCandidate;
        var rawText = candidate?.SyncedLyrics ?? candidate?.PlainLyrics;
        if (candidate is null || string.IsNullOrWhiteSpace(rawText))
        {
            return null;
        }

        var sb = new System.Text.StringBuilder(rawText.Length + 2048);
        var interpolated = GetInterpolatedProgressMs();
        var sampleAgeMs = (long)(DateTimeOffset.UtcNow - _lastSampleAt).TotalMilliseconds;

        sb.AppendLine("=== ABLyrics Lyrics Sync Debug Dump ===");
        sb.AppendLine($"ExportedAt: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}");
        sb.AppendLine();

        sb.AppendLine("--- Track ---");
        sb.AppendLine($"Title: {_trackTitle}");
        sb.AppendLine($"Artist: {_artistName}");
        sb.AppendLine($"Album: {_trackAlbum}");
        sb.AppendLine($"TrackId: {_loadedTrackId ?? "(null)"}");
        sb.AppendLine($"DurationMs: {_trackDurationMs} ({FormatClock(_trackDurationMs)})");
        if (!string.IsNullOrWhiteSpace(_loadedTrackId))
        {
            sb.AppendLine($"PlaybackLink: https://open.spotify.com/track/{_loadedTrackId}");
        }

        sb.AppendLine();
        sb.AppendLine("--- Sync State (why may be off) ---");
        sb.AppendLine($"IsPlaying: {_isPlaying}");
        sb.AppendLine($"SyncOffsetMs: {_syncOffsetMs}");
        sb.AppendLine($"LastPollProgressMs: {_lastProgressMs} ({FormatClock(_lastProgressMs)})");
        sb.AppendLine($"SampleAgeMs: {sampleAgeMs}");
        sb.AppendLine($"InterpolatedProgressMs (= poll + clamp(age) - SyncOffset): {interpolated} ({FormatClock(interpolated)})");
        sb.AppendLine($"DisplayedPrevious: {_previousLine}");
        sb.AppendLine($"DisplayedCurrent: {_currentLine}");
        sb.AppendLine($"DisplayedNext: {_nextLine}");

        sb.AppendLine();
        sb.AppendLine("--- Lyrics Source ---");
        sb.AppendLine($"UiLyricsSource: {_lyricsSource}");
        sb.AppendLine($"CandidateSource: {candidate.Source}");
        sb.AppendLine($"CandidateLabel: {candidate.Label}");
        sb.AppendLine($"CandidateDurationMs: {candidate.DurationMs}");
        sb.AppendLine($"HasSyncedLyrics: {!string.IsNullOrWhiteSpace(candidate.SyncedLyrics)}");
        sb.AppendLine($"HasPlainLyrics: {!string.IsNullOrWhiteSpace(candidate.PlainLyrics)}");
        AppendOriginDebug(sb, candidate.Origin, _trackTitle, _artistName);

        if (!string.IsNullOrWhiteSpace(candidate.SyncedLyrics))
        {
            var data = LrcParser.Parse(candidate.SyncedLyrics);
            sb.AppendLine();
            sb.AppendLine("--- Parsed Timeline (engine input) ---");
            sb.AppendLine("# index\tstartMs\tlrcTag\ttext");
            if (data?.Lines is { Count: > 0 } lines)
            {
                var activeIndex = -1;
                for (var i = 0; i < lines.Count; i++)
                {
                    var start = lines[i].StartTime ?? 0;
                    if (start <= interpolated)
                    {
                        activeIndex = i;
                    }

                    var tag = FormatLrcTag(start);
                    var text = (lines[i].Text ?? string.Empty).Replace('\t', ' ');
                    var marker = i == activeIndex ? " <== current @ interpolated" : string.Empty;
                    sb.AppendLine($"{i}\t{start}\t{tag}\t{text}{marker}");
                }

                if (activeIndex < 0 && lines.Count > 0)
                {
                    sb.AppendLine($"# note: interpolated ({interpolated}ms) is before first line ({lines[0].StartTime ?? 0}ms)");
                }
            }
            else
            {
                sb.AppendLine("# (parser produced no timed lines)");
            }

            sb.AppendLine();
            sb.AppendLine("--- Synced Lyrics (raw) ---");
            sb.AppendLine(candidate.SyncedLyrics.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(candidate.PlainLyrics))
        {
            sb.AppendLine();
            sb.AppendLine("--- Plain Lyrics (raw) ---");
            sb.AppendLine(candidate.PlainLyrics.TrimEnd());
        }

        sb.AppendLine();
        sb.AppendLine("=== End ===");
        return sb.ToString();
    }

    private static void AppendOriginDebug(
        System.Text.StringBuilder sb,
        CandidateOrigin origin,
        string title,
        string artist)
    {
        switch (origin)
        {
            case CandidateOrigin.Local local:
                sb.AppendLine("OriginKind: Local");
                sb.AppendLine($"OriginFilePath: {local.FilePath}");
                sb.AppendLine($"OriginLink: file:///{local.FilePath.Replace('\\', '/')}");
                break;
            case CandidateOrigin.Lrclib lrclib:
                sb.AppendLine("OriginKind: LRCLIB");
                sb.AppendLine($"OriginId: {lrclib.LrclibId}");
                sb.AppendLine($"OriginApiLink: https://lrclib.net/api/get/{lrclib.LrclibId}");
                var lrclibQuery = string.Join(' ', new[] { artist, title }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(lrclibQuery))
                {
                    sb.AppendLine($"OriginSearchLink: https://lrclib.net/?q={Uri.EscapeDataString(lrclibQuery)}");
                }
                break;
            case CandidateOrigin.Netease netease:
                sb.AppendLine("OriginKind: Netease");
                sb.AppendLine($"OriginId: {netease.NeteaseSongId}");
                sb.AppendLine($"OriginLink: https://music.163.com/#/song?id={netease.NeteaseSongId}");
                break;
            default:
                sb.AppendLine($"OriginKind: {origin.GetType().Name}");
                sb.AppendLine($"Origin: {origin}");
                break;
        }
    }

    private static string FormatClock(long ms)
    {
        if (ms < 0) ms = 0;
        var totalSeconds = ms / 1000.0;
        var m = (int)(totalSeconds / 60);
        var s = totalSeconds - m * 60;
        return $"{m:00}:{s:00.000}";
    }

    private static string FormatLrcTag(int ms)
    {
        if (ms < 0) ms = 0;
        var m = ms / 60000;
        var s = (ms % 60000) / 1000;
        var cs = (ms % 1000) / 10;
        return $"[{m:00}:{s:00}.{cs:00}]";
    }

    public event Action? LoadingFlash;
    /// <summary>与 <see cref="LoadingFlash"/> 成对：加载链路结束后触发，供 UI 结束闪烁。</summary>
    public event Action? LoadingFlashCompleted;
    public event Action<bool>? IsPlayingChanged;
    public event Action? SourceStateChanged;
    public event Action<TrackInfo>? LocalLyricsMissing;
    public event Action<long>? ProgressMsChanged;
    public event Action? CandidatePickerRequested;

    public bool IsRunning => _timer.Enabled;

    public bool IsAuthenticated => _activePlaybackSource?.IsConnected ?? false;

    /// <summary>当前播放进度来源（可插拔的播放来源抽象）。</summary>
    public IPlaybackSource? ActivePlaybackSource => _activePlaybackSource;

    /// <summary>当前歌词来源名称（"LRCLIB" / "Netease" / "Local" 等），与公开 API 兼容。</summary>
    public string ActiveSource => _lyricsActiveSource;

    public bool IsSourceConnected => _activePlaybackSource?.IsConnected ?? false;

    public async Task<bool> TryRestoreSessionAsync()
    {
        if (_activePlaybackSource is null) return false;
        if (!_activePlaybackSource.IsAvailable)
        {
            _statusReporter.SetError($"来源不可用：{_activePlaybackSource.DisplayName}");
            return false;
        }

        try
        {
            var restored = await _activePlaybackSource.TryRestoreSessionAsync().ConfigureAwait(false);
            if (!restored)
            {
                _statusReporter.SetError($"请先连接 {_activePlaybackSource.DisplayName}");
                SourceStateChanged?.Invoke();
                return false;
            }

            _statusReporter.SetInfo($"已连接 {_activePlaybackSource.DisplayName}");
            SourceStateChanged?.Invoke();
            return true;
        }
        catch
        {
            _statusReporter.SetError($"请先连接 {_activePlaybackSource.DisplayName}");
            return false;
        }
    }

    private void OnActiveSourceAuthenticationFailed(string reason)
    {
        // Spotify 这类走 OAuth 的 source，refresh_token 被撤销或长期未活动后会触发。
        // 必须立即停止轮询，否则 PollAsync 会以每 800 ms 一次的频率继续打 401。
        Stop();
        _statusReporter.SetError(reason);
        SourceStateChanged?.Invoke();
    }

    public async Task SetActiveSourceAsync(string id, bool restoreOnly = false)
    {
        if (_activePlaybackSource is { } current
            && string.Equals(current.Id, id, StringComparison.Ordinal)
            && current.IsConnected)
        {
            return;
        }

        Stop();
        ClearLyrics();

        var previous = _activePlaybackSource;
        DetachActiveSourceEvents(previous);
        var next = _registry.Get(id);
        if (next is null)
        {
            _activePlaybackSource = null;
            _statusReporter.SetError("未知播放来源");
            SourceStateChanged?.Invoke();
            return;
        }

        if (!next.IsAvailable)
        {
            _activePlaybackSource = next;
            _statusReporter.SetError($"来源不可用：{next.DisplayName}");
            SourceStateChanged?.Invoke();
            return;
        }

        AttachActiveSourceEvents(next);
        _activePlaybackSource = next;
        try
        {
            await next.ConnectAsync().ConfigureAwait(false);
            _statusReporter.SetInfo($"已连接 {next.DisplayName}");
            Start();
        }
        catch (Exception ex)
        {
            _activePlaybackSource = previous;
            DetachActiveSourceEvents(next);
            AttachActiveSourceEvents(previous);
            _statusReporter.SetError($"连接 {next.DisplayName} 失败：{ex.Message}");
        }

        SourceStateChanged?.Invoke();

        if (!restoreOnly && _activePlaybackSource is { } persisted && persisted == next && next.IsConnected)
        {
            try
            {
                new PlaybackStateStore().Save(new PlaybackSettings { ActiveSource = next.Id });
            }
            catch
            {
                // Persist failure is non-fatal.
            }
        }
    }

    public Task LoginAsync()
    {
        if (_activePlaybackSource is null)
        {
            throw new InvalidOperationException("尚未选择播放来源。");
        }
        return _activePlaybackSource.ConnectAsync();
    }

    /// <summary>
    /// 连接当前活动播放来源并启动轮询。这是「连接播放源」的唯一入口，
    /// 保证鉴权成功后立即开始拉取播放状态。
    /// </summary>
    /// <remarks>
    /// 修复：设置窗旧写法直接调 <see cref="IPlaybackSource.ConnectAsync"/>（只鉴权），
    /// 绕过了本类，导致 <see cref="_timer"/> 永不启动 → 完全读不到播放状态。
    /// 所有「连接播放源」的 UI 都应该走这里。
    /// </remarks>
    public async Task<bool> ConnectActiveSourceAsync()
    {
        if (_activePlaybackSource is null)
        {
            _statusReporter.SetError("未配置播放来源");
            return false;
        }

        try
        {
            await _activePlaybackSource.ConnectAsync().ConfigureAwait(false);
            _statusReporter.SetInfo($"已连接 {_activePlaybackSource.DisplayName}");
            Start();
            SourceStateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            _statusReporter.SetError($"连接 {_activePlaybackSource.DisplayName} 失败：{ex.Message}");
            SourceStateChanged?.Invoke();
            return false;
        }
    }

    public void Logout()
    {
        Stop();
        _activePlaybackSource?.Disconnect();
        ResetDisplay("已断开当前播放来源");
        SourceStateChanged?.Invoke();
    }

    public void Start()
    {
        if (_activePlaybackSource is null || !_activePlaybackSource.IsConnected)
        {
            _statusReporter.SetError(_activePlaybackSource is null
                ? "未配置播放来源"
                : $"请先连接 {_activePlaybackSource.DisplayName}");
            return;
        }

        if (!_timer.Enabled)
        {
            _timer.Start();
            _statusReporter.SetInfo("正在监听播放…");
        }

        // 立即拉一次，避免首屏空等一个 Poll 周期。
        _ = PollAsync();
    }

    public void Stop()
    {
        _timer.Stop();
    }

    /// <summary>
    /// UI 插值计时器（DispatcherTimer, 16ms）调用的唯一渲染入口。
    /// 单一写线程语义：歌词行的显示字段（CurrentLine/PreviousLine/NextLine/IsLyricsActive/
    /// ShouldCenterTrackInfo）只在这里更新，轮询线程只改快照字段，从根本上消除双线程无锁写歌词帧的竞争。
    /// 不再用 !IsPlaying 提前 return —— 暂停时也渲染，保证切歌/暂停后首帧立即正确（代价是 16ms 渲染一次，可忽略）。
    /// </summary>
    public void TickInterpolation()
    {
        UpdateLyricFrame(GetInterpolatedProgressMs());
    }

    public async Task SetSourceAsync(string sourceName)
    {
        _lyricsActiveSource = sourceName;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveSource)));
        // 用户显式切源：绕过 override，直接按 source 名取。
        await LoadLyricsAsync(new LyricsLoadRequest
        {
            Source = LyricsLoadSource.ExplicitSource,
            ExplicitSourceName = sourceName,
            FlashOnLoading = true,
            PromptLocalMissing = true,
            FlushFrameImmediately = false,
        }).ConfigureAwait(false);
    }

    public async Task ForceReloadAsync()
    {
        if (_loadedTrackId is null) return;
        // 🔄 强制走在线源兜底链，不读 override；和"切源"语义对齐。
        await LoadLyricsAsync(new LyricsLoadRequest
        {
            Source = LyricsLoadSource.Default,
            FailurePolicy = LyricsLoadFailurePolicy.FallbackToNext,
            FlashOnLoading = true,
            FlushFrameImmediately = false,
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// 显式重载当前曲目。等价于按当前源（"Local" 时弹缺失提示）重新取一遍。
    /// 保留原方法名以便测试与老代码使用。
    /// </summary>
    internal async Task ReloadCurrentTrackAsync()
    {
        if (_loadedTrackId is null) return;
        // 按当前源选择：Local → 走 ExplicitSource + 提示；其它 → 也走 ExplicitSource；
        // 空源 → 走默认 LRCLIB 兜底。
        if (string.IsNullOrWhiteSpace(_lyricsActiveSource))
        {
            await LoadLyricsAsync(new LyricsLoadRequest
            {
                Source = LyricsLoadSource.Default,
                FailurePolicy = LyricsLoadFailurePolicy.FallbackToNext,
                FlashOnLoading = true,
                FlushFrameImmediately = false,
            }).ConfigureAwait(false);
            return;
        }

        await LoadLyricsAsync(new LyricsLoadRequest
        {
            Source = LyricsLoadSource.ExplicitSource,
            ExplicitSourceName = _lyricsActiveSource,
            FlashOnLoading = _lyricsActiveSource != "Local",
            PromptLocalMissing = true,
            FlushFrameImmediately = false,
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// 清除当前曲目的覆盖项（picker 的 ✕ 按钮走这里），然后按"无 override"重新加载。
    /// </summary>
    public Task ReloadWithoutOverrideAsync()
    {
        if (_loadedTrackId is null) return Task.CompletedTask;
        var track = SnapshotCurrentTrack();
        var key = TrackKey.From(track);
        _overrides.Remove(key);
        return LoadLyricsAsync(new LyricsLoadRequest
        {
            Source = LyricsLoadSource.Default,
            FailurePolicy = LyricsLoadFailurePolicy.FallbackToNext,
            FlashOnLoading = true,
            FlushFrameImmediately = false,
        });
    }

    /// <summary>
    /// 唯一的"加载歌词"入口。所有 UI 操作都收敛到这里。
    /// 副作用（LoadingFlash / StatusText / LyricsSource / 引擎喂入 / Local 缺失提示）一律集中处理。
    /// </summary>
    internal async Task LoadLyricsAsync(LyricsLoadRequest request)
    {
        if (_loadedTrackId is null) return;

        var track = SnapshotCurrentTrack();

        var flashed = false;
        // reporter.BeginLoading 与 LoadingFlash 独立：UI 闪烁与否不能影响文案状态机推进，
        // 否则 FlashOnLoading=false 时 success 后文本仍停留在上一次的状态，事件不发。
        // initialSource 尽量用请求里能知道的真实源（OverrideOrigin / ExplicitCandidate.Source），
        // 避免出现“正在尝试 LRCLIB…”但实际在加载本地 LRC 的误导。
        var initialSource = ResolveInitialSourceName(request);
        _statusReporter.BeginLoading(initialSource);
        if (request.FlashOnLoading && ShouldFlashFor(request))
        {
            LoadingFlash?.Invoke();
            flashed = true;
        }

        try
        {
            var candidate = await ResolveCandidateAsync(track, request).ConfigureAwait(false);

            ApplyCandidateToEngine(candidate, track.DurationMs);
            _overrideCandidate = candidate;
            LyricsSource = ResolveLyricsSource(candidate, request);
            if (candidate is not null)
            {
                _statusReporter.MarkSuccess();
            }
            else
            {
                if (request.Source == LyricsLoadSource.OverrideOnly
                    || (request.Source == LyricsLoadSource.Default && request.FailurePolicy == LyricsLoadFailurePolicy.PreserveOverride))
                {
                    _statusReporter.MarkFailure("Override");
                }
                else if (request.Source == LyricsLoadSource.ExplicitSource)
                {
                    _statusReporter.MarkFailure(request.ExplicitSourceName ?? "Final");
                }
                else
                {
                    _statusReporter.MarkFailure("Final");
                }
            }

            if (request.PromptLocalMissing
                && request.Source == LyricsLoadSource.ExplicitSource
                && request.ExplicitSourceName == "Local"
                && candidate is null)
            {
                TriggerLocalMissingPrompt(track);
            }

            if (request.FlushFrameImmediately)
            {
                UpdateLyricFrame(GetInterpolatedProgressMs());
            }
        }
        finally
        {
            if (flashed)
            {
                LoadingFlashCompleted?.Invoke();
            }
        }
    }

    private TrackInfo SnapshotCurrentTrack() => new()
    {
        Id = _loadedTrackId ?? string.Empty,
        Name = _trackTitle,
        Artist = _artistName,
        Album = _trackAlbum,
        DurationMs = _trackDurationMs,
    };

    private static bool ShouldFlashFor(LyricsLoadRequest request) => request.Source switch
    {
        LyricsLoadSource.ExplicitSource => request.ExplicitSourceName != "Local",
        LyricsLoadSource.Default => true,
        _ => true,
    };

    private async Task<LyricsCandidate?> ResolveCandidateAsync(TrackInfo track, LyricsLoadRequest request)
    {
        switch (request.Source)
        {
            case LyricsLoadSource.ExplicitCandidate:
                return NormalizeCandidate(request.ExplicitCandidate);

            case LyricsLoadSource.ExplicitSource:
                {
                    var source = request.ExplicitSourceName ?? string.Empty;
                    var candidate = await _lyricsService.FetchFromSourceAsync(track, source).ConfigureAwait(false);
                    return NormalizeCandidate(candidate);
                }

            case LyricsLoadSource.OverrideOnly:
                {
                    if (request.OverrideOrigin is null) return null;
                    var candidate = await _lyricsService
                        .FetchCandidateAsync(track, request.OverrideOrigin).ConfigureAwait(false);
                    return NormalizeCandidate(candidate);
                }

            case LyricsLoadSource.Default:
                {
                    var key = TrackKey.From(track);
                    if (_overrides.TryGetValue(key, out var persisted))
                    {
                        var candidate = await _lyricsService
                            .FetchCandidateAsync(track, persisted).ConfigureAwait(false);
                        if (candidate is not null)
                        {
                            return NormalizeCandidate(candidate);
                        }
                        // PreserveOverride：override 失败保留状态，不回退；由 LyricsStatusReporter.MarkFailure("Override") 提示。
                        if (request.FailurePolicy == LyricsLoadFailurePolicy.PreserveOverride)
                        {
                            return null;
                        }
                    }

                    var lyrics = await _lyricsService.FetchLyricsAsync(track).ConfigureAwait(false);
                    return NormalizeCandidate(lyrics);
                }

            default:
                return null;
        }
    }

    private static LyricsCandidate? NormalizeCandidate(LyricsCandidate? candidate)
    {
        if (candidate is null) return null;
        var (synced, plain) = LyricsTextNormalizer.NormalizeAll(candidate.SyncedLyrics, candidate.PlainLyrics);
        return new LyricsCandidate
        {
            Source = candidate.Source,
            Label = candidate.Label,
            SyncedLyrics = synced,
            PlainLyrics = plain,
            DurationMs = candidate.DurationMs,
            Origin = candidate.Origin,
            IsAvailable = candidate.IsAvailable,
        };
    }

    private string ResolveLyricsSource(LyricsCandidate? candidate, LyricsLoadRequest request)
    {
        if (candidate is not null) return candidate.Source;
        // 没拿到歌词时：保留原有"显示当前来源"的语义。
        return request.Source switch
        {
            LyricsLoadSource.ExplicitSource => request.ExplicitSourceName ?? string.Empty,
            LyricsLoadSource.OverrideOnly => string.Empty,
            // Default 链未命中且用户尚未显式切源时，回退到可用源列表首项（通常为 LRCLIB），
            // 避免 AppBar 源标签只剩下拉三角。
            _ => string.IsNullOrEmpty(_lyricsActiveSource)
                ? (_lyricsService.AvailableSources.Count > 0
                    ? _lyricsService.AvailableSources[0]
                    : "LRCLIB")
                : _lyricsActiveSource,
        };
    }

    private static string ResolveInitialSourceName(LyricsLoadRequest request) => request.Source switch
    {
        LyricsLoadSource.ExplicitSource => request.ExplicitSourceName ?? "LRCLIB",
        // OverrideOnly：override origin 可以推断出本地文件 / 在线源，优先于默认 LRCLIB。
        LyricsLoadSource.OverrideOnly => request.OverrideOrigin switch
        {
            CandidateOrigin.Local => "Local",
            CandidateOrigin.Lrclib => "LRCLIB",
            CandidateOrigin.Netease => "Netease",
            _ => "LRCLIB",
        },
        // ExplicitCandidate：用户已确认的候选，其 source 已知。
        LyricsLoadSource.ExplicitCandidate => string.IsNullOrWhiteSpace(request.ExplicitCandidate?.Source)
            ? "LRCLIB"
            : request.ExplicitCandidate!.Source,
        LyricsLoadSource.Default => "LRCLIB",
        _ => "LRCLIB",
    };

    private void TriggerLocalMissingPrompt(TrackInfo track)
    {
        bool added;
        lock (_localPromptLock)
        {
            added = _localPromptedTrackIds.Add(track.Id);
        }
        if (added && _lyricsBehavior.Current.PromptForLocalLyricsOnMissing)
        {
            LocalLyricsMissing?.Invoke(track);
        }
    }

    private async Task PollAsync()
    {
        // 禁止重叠轮询：429 退避期间若继续开新请求会把 Spotify 限流打成死循环。
        if (Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (DateTimeOffset.UtcNow < _rateLimitedUntil)
            {
                return;
            }

            if (_activePlaybackSource is null || !_activePlaybackSource.IsConnected)
            {
                Stop();
                _statusReporter.SetError(_activePlaybackSource is null
                    ? "未配置播放来源"
                    : $"请先连接 {_activePlaybackSource.DisplayName}");
                return;
            }

            var playback = await _activePlaybackSource.GetSnapshotAsync().ConfigureAwait(false);
            if (playback is null)
            {
                bool wasPlaying;
                lock (_stateLock)
                {
                    wasPlaying = _isPlaying;
                    _isPlaying = false;
                }
                if (wasPlaying)
                {
                    IsPlayingChanged?.Invoke(false);
                }
                ClearLyrics();
                TrackTitle = string.Empty;
                ArtistName = string.Empty;
                _statusReporter.Clear();
                return;
            }

            TrackTitle = playback.Track.Name;
            ArtistName = playback.Track.Artist;
            bool wasPlaying2;
            bool nowPlaying;
            lock (_stateLock)
            {
                wasPlaying2 = _isPlaying;
                nowPlaying = playback.IsPlaying;
                _isPlaying = nowPlaying;
                _lastProgressMs = playback.ProgressMs;
                _lastSampleAt = DateTimeOffset.UtcNow;
            }
            if (wasPlaying2 != nowPlaying)
            {
                IsPlayingChanged?.Invoke(nowPlaying);
            }

            string loadedTrackId;
            lock (_stateLock)
            {
                loadedTrackId = _loadedTrackId ?? string.Empty;
            }

            if (loadedTrackId != playback.Track.Id)
            {
                await LoadTrackAsync(playback.Track).ConfigureAwait(false);
            }

            // 帧渲染统一交给 UI 插值计时器（TickInterpolation，16ms），轮询线程不再直接 UpdateLyricFrame，
            // 保证歌词帧只有一个写线程。这里只更新快照字段，UI 在下一个 16ms tick 内拿到新进度。
        }
        catch (Exception ex)
        {
            if (ex.Message.Contains("429", StringComparison.Ordinal))
            {
                // 限流后冷却 60s，避免继续打 currently-playing。
                _rateLimitedUntil = DateTimeOffset.UtcNow.AddSeconds(60);
                _statusReporter.SetError("Spotify 限流中，60 秒后重试");
            }
            else
            {
                _statusReporter.SetError(ex.Message);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _pollInFlight, 0);
        }
    }

    private async Task LoadTrackAsync(TrackInfo track)
    {
        _loadedTrackId = track.Id;
        _trackDurationMs = track.DurationMs;
        _trackAlbum = track.Album;
        TrackTitle = track.Name;
        ArtistName = track.Artist;
        lock (_stateLock)
        {
            _trackInfoLayout.ResetForNewTrack();
        }
        ShouldCenterTrackInfo = true;
        ClearLyricLines();
        // 立刻同步清空引擎，防止 await 网络/文件 IO 期间 PollAsync 用旧引擎数据
        // 重新喂出上一首歌的 CurrentLine/PreviousLine（Bug 3）。
        lock (_stateLock)
        {
            _syncEngine.Clear();
        }

        var key = TrackKey.From(track);
        if (_overrides.TryGetValue(key, out var persisted))
        {
            await LoadLyricsAsync(new LyricsLoadRequest
            {
                Source = LyricsLoadSource.OverrideOnly,
                OverrideOrigin = persisted,
                FailurePolicy = LyricsLoadFailurePolicy.PreserveOverride,
                FlashOnLoading = false,
                FlushFrameImmediately = false,
            }).ConfigureAwait(false);
            return;
        }

        await LoadLyricsAsync(new LyricsLoadRequest
        {
            Source = LyricsLoadSource.Default,
            FailurePolicy = LyricsLoadFailurePolicy.FallbackToNext,
            FlashOnLoading = true,
            FlushFrameImmediately = false,
        }).ConfigureAwait(false);
    }

    private long GetInterpolatedProgressMs()
    {
        // 快照字段由轮询线程写、本方法（UI 线程）读，跨线程读取必须加锁。
        long lastProgressMs;
        bool isPlaying;
        DateTimeOffset lastSampleAt;
        lock (_stateLock)
        {
            lastProgressMs = _lastProgressMs;
            isPlaying = _isPlaying;
            lastSampleAt = _lastSampleAt;
        }

        if (!isPlaying)
        {
            return Math.Max(0, lastProgressMs - _syncOffsetMs);
        }

        var elapsed = (long)(DateTimeOffset.UtcNow - lastSampleAt).TotalMilliseconds;
        // clamp 上限设为 4 个 Poll 周期：HTTP 抖动常使 PollAsync 1~3s 才回来一次，
        // 旧值 PollIntervalMs (800ms) 会让进度被"压"住从而歌词落后真实播放 1+ 秒。
        // 超过该阈值时放弃插值、用上次 Poll 的进度，宁可歌词"停一下"也不要持续滞后。
        const int InterpolationClampMs = PollIntervalMs * 4;
        var clamped = Math.Min(elapsed, InterpolationClampMs);
        return lastProgressMs + clamped - _syncOffsetMs;
    }

    /// <summary>
    /// 触发候选选择窗口请求事件，由 <see cref="App"/> 在 UI 线程响应并弹出窗口。
    /// </summary>
    public void OpenCandidatePicker()
    {
        CandidatePickerRequested?.Invoke();
    }

    /// <summary>
    /// 强制清空状态栏文本（不切状态机状态）。UI 宿主 (LyricsHostLifecycle) 的 2 秒倒计时到期时调用。
    /// </summary>
    public void ClearStatusText() => _statusReporter.Clear();

    /// <summary>
    /// 用户在候选窗口里点了 [确认]：立即把指定候选喂入主引擎并持久化为覆盖项。
    /// 同步触发一次 <see cref="UpdateLyricFrame"/>，让 AppBar/Overlay 立刻拿到新歌词行
    /// （否则要等下次 Poll 周期——若用户暂停中，可能要等很久）。
    /// </summary>
    public async Task ApplyCandidateAsync(LyricsCandidate candidate)
    {
        if (_loadedTrackId is null) return;

        var track = SnapshotCurrentTrack();
        var key = TrackKey.From(track);
        _overrides[key] = candidate.Origin;
        _overrideStore.Save(key, candidate.Origin);

        await LoadLyricsAsync(new LyricsLoadRequest
        {
            Source = LyricsLoadSource.ExplicitCandidate,
            ExplicitCandidate = candidate,
            FlashOnLoading = true,
            FlushFrameImmediately = true,
        }).ConfigureAwait(false);
    }

    private void ApplyCandidateToEngine(LyricsCandidate? candidate, int durationMs)
    {
        // 歌词引擎由轮询线程写、UI 线程 GetFrame 读，写入必须加锁（临界区内无事件触发，安全）。
        lock (_stateLock)
        {
            _syncEngine.SetDurationMs(durationMs);
            if (candidate is null)
            {
                _syncEngine.Clear();
                return;
            }

            if (!string.IsNullOrWhiteSpace(candidate.SyncedLyrics))
            {
                var data = LrcParser.Parse(candidate.SyncedLyrics);
                var plain = string.IsNullOrWhiteSpace(candidate.PlainLyrics)
                    ? Array.Empty<string>()
                    : candidate.PlainLyrics.Split(
                        ['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                _syncEngine.LoadParsed(data, plain);
            }
            else
            {
                // plain-only / 空歌词：不同步，不加载到引擎。
                _syncEngine.Clear();
            }
        }
    }

    private void UpdateLyricFrame(long progressMs)
    {
        // 从引擎算帧 + 更新布局状态在锁内（与轮询线程写引擎互斥）；
        // CurrentLine 等显示字段的赋值、以及一切事件都在锁外，避免持锁触发
        // PropertyChanged→Dispatcher.Invoke 造成轮询线程持锁等 UI 的死锁。
        LyricsFrame frame;
        var centerChanged = false;
        var centerValue = true;
        lock (_stateLock)
        {
            frame = _syncEngine.GetFrame(progressMs);
            var shouldShow = frame.IsActive && !string.IsNullOrWhiteSpace(frame.CurrentLine);
            centerChanged = _trackInfoLayout.Update(shouldShow, frame.MsUntilNextNonEmptyLine);
            centerValue = _trackInfoLayout.ShouldCenter;
        }

        var shouldShowLyrics = frame.IsActive && !string.IsNullOrWhiteSpace(frame.CurrentLine);
        IsLyricsActive = shouldShowLyrics;

        if (centerChanged)
        {
            ShouldCenterTrackInfo = centerValue;
        }

        if (shouldShowLyrics)
        {
            CurrentLine = frame.CurrentLine;
            PreviousLine = frame.PreviousLine;
            NextLine = frame.NextLine;
        }
        else
        {
            CurrentLine = string.Empty;
            PreviousLine = string.Empty;
            NextLine = string.Empty;
        }

        ProgressMsChanged?.Invoke(progressMs);
    }

    private void ResetDisplay(string status)
    {
        _statusReporter.SetError(status);
        TrackTitle = string.Empty;
        ArtistName = string.Empty;
        LyricsSource = string.Empty;
        _loadedTrackId = null;
        ClearLyrics();
    }

    private void ClearLyrics()
    {
        ClearLyricLines();
        lock (_stateLock)
        {
            _syncEngine.Clear();
        }
        lock (_localPromptLock)
        {
            _localPromptedTrackIds.Clear();
        }
    }

    private void ClearLyricLines()
    {
        lock (_stateLock)
        {
            _trackInfoLayout.Reset();
        }
        ShouldCenterTrackInfo = true;
        IsLyricsActive = false;
        CurrentLine = string.Empty;
        PreviousLine = string.Empty;
        NextLine = string.Empty;
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void InjectLoadedTrack(TrackInfo track)
    {
        _loadedTrackId = track.Id;
        _trackDurationMs = track.DurationMs;
        _trackAlbum = track.Album;
        TrackTitle = track.Name;
        ArtistName = track.Artist;
    }

    internal void ClearLocalPromptState()
    {
        lock (_localPromptLock)
        {
            _localPromptedTrackIds.Clear();
        }
    }

    public void Dispose()
    {
        DetachActiveSourceEvents(_activePlaybackSource);
        _timer.Stop();
        _timer.Dispose();
    }

    private void AttachActiveSourceEvents(IPlaybackSource? source)
    {
        if (source is null) return;
        source.AuthenticationFailed += OnActiveSourceAuthenticationFailed;
    }

    private void DetachActiveSourceEvents(IPlaybackSource? source)
    {
        if (source is null) return;
        source.AuthenticationFailed -= OnActiveSourceAuthenticationFailed;
    }
}
