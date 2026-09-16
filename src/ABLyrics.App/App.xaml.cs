using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services;
using ABLyrics.App.Services.Lyrics;
using ABLyrics.App.Services.Playback;
using ABLyrics.App.Services.Spotify;
using ABLyrics.App.Views;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ABLyrics.App;

public partial class App : System.Windows.Application
{
    public static AppSettings Settings { get; private set; } = new();
    public static PlaybackCoordinator Coordinator { get; private set; } = null!;
    public static DisplaySettingsService DisplaySettings { get; private set; } = null!;
    public static LyricsBehaviorService LyricsBehavior { get; private set; } = null!;

    public static PlaybackSourceRegistry GetPlaybackSourceRegistry()
    {
        var app = (App)Current;
        return app._sourceRegistry ?? throw new InvalidOperationException("Registry 尚未初始化。");
    }

    internal static Services.Lyrics.LocalLyricsProvider GetLocalLyricsProvider()
    {
        return new Services.Lyrics.LocalLyricsProvider(Settings);
    }

    private void OnCoordinatorSourceStateChanged()
    {
        UpdateTooltip();
        UpdateMenuStates();
    }

    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayContextMenu;
    private AppBarWindow? _appBarWindow;
    private Forms.ToolStripMenuItem? _appBarToggle;

    private PlaybackSourceRegistry? _sourceRegistry;
    private Services.Lyrics.LyricsSearchService? _searchService;
    private Configuration.LyricsOverrideStore? _overrideStore;
    private Views.LyricsCandidatePickerWindow? _candidatePicker;
    private IReadOnlyDictionary<string, bool> _libraryAvailability = new Dictionary<string, bool>();
    public static event Action<IReadOnlyDictionary<string, bool>>? LibraryAvailabilityChanged;
    public static IReadOnlyDictionary<string, bool> LibraryAvailability =>
        Current is App app ? app._libraryAvailability : new Dictionary<string, bool>();

    protected override void OnStartup(StartupEventArgs e)
    {
        // 托盘常驻：禁止“最后一个窗口关闭即退出”，否则关设置窗会把进程一起干掉。
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        if (DevExceptionReporter.IsEnabled)
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        Settings = ConfigurationLoader.Load();

        var displayDefaults = new DisplayStyleSettings
        {
            BarHeight = Settings.Ui.AppBarHeight,
        };
        DisplaySettings = new DisplaySettingsService(displayDefaults);

        var authService = new SpotifyAuthService(Settings);
        var playbackService = new SpotifyPlaybackService(authService);
        var lyricsService = new LyricsService(Settings);
        LyricsBehavior = new LyricsBehaviorService(new LyricsBehaviorSettings());

        _sourceRegistry = new PlaybackSourceRegistry();

        // Spotify 元数据增强器：仅当开关开启时装配（增强失败会静默回退 SMTC 元数据）
        ISpotifyTrackMetadataEnricher? enricher = null;
        if (Settings.Playback.SpotifyEnhanced)
        {
            enricher = new SpotifyTrackMetadataEnricher(
                playbackService,
                authService,
                () => Settings.Playback.SpotifyEnhanced,
                new SpotifyEnrichmentCache());
        }

        // SMTC 为唯一播放来源；进度来自本地读取，不产生网络请求。
        // 注意：SystemMediaSessionReader 构造时会同步等待 WinRT RequestAsync()，
        // 必须在 UI/STA 线程构造（OnStartup 满足）。
        _sourceRegistry.Register(new SystemMediaPlaybackSource(
            new SystemMediaSessionReader(),
            enricher));

        _searchService = new Services.Lyrics.LyricsSearchService(Settings);
        _overrideStore = new Configuration.LyricsOverrideStore();

        Coordinator = new PlaybackCoordinator(
            _sourceRegistry,
            Settings.Playback.ActiveSource,
            lyricsService,
            LyricsBehavior,
            DisplaySettings,
            _searchService,
            _overrideStore);
        Coordinator.IsPlayingChanged += OnIsPlayingChanged;
        Coordinator.SourceStateChanged += () => Dispatcher.BeginInvoke(OnCoordinatorSourceStateChanged);
        Coordinator.CandidatePickerRequested += () => Dispatcher.BeginInvoke(ShowCandidatePicker);

        CreateTrayIcon();

        _ = TryRestoreSessionAsync();
        _ = ProbeLibraryAvailabilityAsync();

        base.OnStartup(e);
    }

    private async Task ProbeLibraryAvailabilityAsync()
    {
        if (_searchService is null) return;
        try
        {
            var result = await _searchService.ProbeAsync().ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                _libraryAvailability = result;
                LibraryAvailabilityChanged?.Invoke(result);
            });
        }
        catch (Exception ex)
        {
            DevExceptionReporter.Show(ex, "歌词库探活失败");
        }
    }

    private async Task TryRestoreSessionAsync()
    {
        try
        {
            if (await Coordinator.TryRestoreSessionAsync())
            {
                Coordinator.Start();
            }
        }
        catch (Exception ex)
        {
            if (DevExceptionReporter.IsEnabled)
            {
                DevExceptionReporter.Show(ex, "播放来源会话恢复失败");
            }
        }
        finally
        {
            UpdateMenuStates();
            UpdateTooltip();
        }
    }

    private void CreateTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = Drawing.Icon.ExtractAssociatedIcon(
                System.Reflection.Assembly.GetExecutingAssembly().Location),
            Text = "ABLyrics",
            Visible = true,
        };

        _trayContextMenu = BuildTrayContextMenu();
        _trayIcon.ContextMenuStrip = _trayContextMenu;
    }

    /// <summary>
    /// 外部可以通过 App.GetTrayContextMenu() 获取与托盘相同的右键菜单。
    /// </summary>
    public static Forms.ContextMenuStrip GetTrayContextMenu()
    {
        var app = (App)Current;
        return app._trayContextMenu ?? app.BuildTrayContextMenu();
    }

    private Forms.ContextMenuStrip BuildTrayContextMenu()
    {
        var menu = new Forms.ContextMenuStrip();

        menu.Items.Add(new Forms.ToolStripMenuItem("ABLyrics") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripSeparator());

        

        var pickerItem = new Forms.ToolStripMenuItem("选择歌词版本…");
        pickerItem.Click += (_, _) => Dispatcher.BeginInvoke(ShowCandidatePicker);
        menu.Items.Add(pickerItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var settingsItem = new Forms.ToolStripMenuItem("设置…");
        settingsItem.Click += (_, _) => OnStyleSettingsClick();
        menu.Items.Add(settingsItem);

        // 临时调试入口：导出当前正在使用的歌词原文（仅 DEBUG）。
        if (DevExceptionReporter.IsEnabled)
        {
            menu.Items.Add(new Forms.ToolStripSeparator());
            var exportItem = new Forms.ToolStripMenuItem("导出歌词调试信息…");
            exportItem.Click += (_, _) => Dispatcher.BeginInvoke(ExportCurrentLyrics);
            menu.Items.Add(exportItem);

            // 调试入口：手动切换 AppBar（生产环境下 AppBar 会随 Spotify 播放自动弹出）。
            menu.Items.Add(new Forms.ToolStripSeparator());
            _appBarToggle = new Forms.ToolStripMenuItem("AppBar");
            _appBarToggle.Click += (_, _) => Dispatcher.BeginInvoke(ToggleAppBar);
            menu.Items.Add(_appBarToggle);
        }

        menu.Items.Add(new Forms.ToolStripSeparator());

        var exitItem = new Forms.ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => Shutdown();
        menu.Items.Add(exitItem);

        return menu;
    }

    private void UpdateMenuStates()
    {
        if (_appBarToggle is not null) _appBarToggle.Checked = _appBarWindow is not null;
    }

    private void UpdateTooltip()
    {
        if (_trayIcon is null) return;

        if (Coordinator.ActivePlaybackSource is null)
        {
            _trayIcon.Text = "ABLyrics\n未配置播放来源";
            return;
        }

        if (!Coordinator.IsSourceConnected)
        {
            _trayIcon.Text = $"ABLyrics\n请先连接 {Coordinator.ActivePlaybackSource.DisplayName}";
            return;
        }

        var title = Coordinator.TrackTitle;
        var artist = Coordinator.ArtistName;
        var line = Coordinator.CurrentLine;
        var source = Coordinator.LyricsSource;

        if (string.IsNullOrWhiteSpace(title))
        {
            _trayIcon.Text = "ABLyrics\n未在播放";
            return;
        }

        var tip = $"ABLyrics\n🎵 {title} - {artist}";
        if (!string.IsNullOrWhiteSpace(line))
        {
            tip += $"\n歌词：{line}";
        }
        if (!string.IsNullOrWhiteSpace(source))
        {
            tip += $" | 来源：{source}";
        }

        _trayIcon.Text = tip.Length > 128 ? tip[..125] + "…" : tip;
    }

    private void ToggleAppBar()
    {
        if (_appBarWindow is not null)
        {
            _appBarWindow.Close();
            _appBarWindow = null;
        }
        else
        {
            ShowAppBar();
        }
        UpdateMenuStates();
    }

    private void ShowAppBar()
    {
        if (_appBarWindow is not null) return;

        _appBarWindow = new AppBarWindow(Coordinator, DisplaySettings);
        _appBarWindow.Closed += (_, _) =>
        {
            _appBarWindow = null;
            UpdateMenuStates();
        };
        _appBarWindow.Show();
    }

    

    private void OnStyleSettingsClick()
    {
        try
        {
            var window = new StyleSettingsWindow(DisplaySettings, Coordinator, LyricsBehavior);
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            DevExceptionReporter.Show(ex, "打开样式设置失败");
            if (!DevExceptionReporter.IsEnabled)
            {
                System.Windows.MessageBox.Show(ex.Message, "样式设置", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }
    }

    /// <summary>
    /// DEBUG 临时功能：导出同步排查快照（进度/偏移/来源链接/时间轴/原文）。
    /// </summary>
    private void ExportCurrentLyrics()
    {
        var dump = Coordinator.TryBuildLyricsDebugDump();
        if (string.IsNullOrWhiteSpace(dump))
        {
            System.Windows.MessageBox.Show(
                "当前没有可导出的歌词。",
                "导出歌词调试信息",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        var track = new TrackInfo
        {
            Id = Coordinator.GetCurrentTrackId() ?? string.Empty,
            Name = Coordinator.TrackTitle,
            Artist = Coordinator.ArtistName,
            Album = Coordinator.TrackAlbum,
            DurationMs = 0,
        };
        var stem = string.IsNullOrWhiteSpace(track.Name)
            ? "lyrics-debug"
            : Path.GetFileNameWithoutExtension(LocalLyricsProvider.BuildFileNamePublic(track));
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出歌词调试信息",
            Filter = "调试报告 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FilterIndex = 1,
            FileName = $"{stem}.sync-debug.{stamp}.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            OverwritePrompt = true,
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, dump, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            DevExceptionReporter.Show(ex, "导出歌词调试信息失败");
            System.Windows.MessageBox.Show(
                ex.Message,
                "导出歌词调试信息",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// 创建或激活选版本窗口。单例：关闭按钮 = Hide，不释放。
    /// 每次开窗都把当前在播的曲目重新绑定到窗口，避免切歌后仍显示旧曲目。
    /// </summary>
    public void ShowCandidatePicker()
    {
        if (_searchService is null || _overrideStore is null) return;

        TrackInfo? track = null;
        if (Coordinator.GetCurrentTrackId() is { } trackId
            && !string.IsNullOrEmpty(trackId))
        {
            track = new TrackInfo
            {
                Id = trackId,
                Name = Coordinator.TrackTitle,
                Artist = Coordinator.ArtistName,
                Album = Coordinator.TrackAlbum,
                DurationMs = 0,
            };
        }

        if (_candidatePicker is null)
        {
            _candidatePicker = new LyricsCandidatePickerWindow(
                Coordinator, _searchService, _overrideStore, track);
        }
        else
        {
            // 单例复用：必须把最新 track 同步到窗口，否则会一直显示首次打开时的歌。
            _candidatePicker.RebindForTrack(track);
        }

        if (_candidatePicker.WindowState == WindowState.Minimized)
        {
            _candidatePicker.WindowState = WindowState.Normal;
        }
        _candidatePicker.Show();
        _candidatePicker.Activate();
    }

    private void OnIsPlayingChanged(bool isPlaying)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateTooltip();
            if (isPlaying && _appBarWindow is null)
            {
                ShowAppBar();
                UpdateMenuStates();
            }
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (DevExceptionReporter.IsEnabled)
        {
            DispatcherUnhandledException -= OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        }

        _appBarWindow?.Close();
        _candidatePicker?.Close();
        Coordinator.Dispose();
        _trayIcon?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        DevExceptionReporter.Show(e.Exception, "未处理的 UI 线程异常");
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            DevExceptionReporter.Show(ex, "未处理的应用域异常");
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        DevExceptionReporter.Show(e.Exception, "未观察到的 Task 异常");
        e.SetObserved();
    }
}
