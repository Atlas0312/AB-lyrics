# ABLyrics Agent Context

项目约定、模块入口与常见任务指针。改代码前先来这里查一遍。

## 1. 项目身份

- 名称：ABLyrics（前身 SpotLyrics）
- 平台：Windows 桌面 / .NET 8 / WPF + WPF-UI 3.1.1
- 主入口：`src/ABLyrics.App/App.xaml.cs`（`App : Application`）
- 测试：`tests/ABLyrics.App.Tests/`（xUnit；`internal` 通过 `InternalsVisibleTo` 可见）

## 2. 构建与运行

```bash
dotnet build ABLyrics.sln
dotnet test  ABLyrics.sln
```

约定：

- 中文注释写业务逻辑；技术术语保留英文。
- `internal sealed class` 用于同程序集辅助；`public sealed class` 用于跨层服务。
- 异常在 DEBUG 走 `DevExceptionReporter.Show(ex, title)`；不弹窗。
- WPF 跨线程更新统一 `Dispatcher.Invoke` / `Dispatcher.BeginInvoke`。

## 3. 模块清单

| 层 | 路径 | 责任 |
|----|------|------|
| 播放来源抽象 | `Services/Playback/IPlaybackSource.cs` | **`SystemMediaPlaybackSource` 是唯一实现**（本地 SMTC 读取，不产生网络请求）；注册表 `PlaybackSourceRegistry` |
| SMTC 会话读取 | `Services/Playback/SystemMediaSessionReader.cs` | WinRT `GlobalSystemMediaTransportControlsSessionManager`；`TryGetMediaPropertiesAsync` 必须 `await` |
| Spotify 元数据增强 | `Services/Playback/SpotifyTrackMetadataEnricher.cs` | 可选增强：补精确曲目 ID / ISRC；四条件门禁 + 5s 缓存 + 2s 超时，失败静默回退 |
| 进度审计日志 | `Services/ProgressAuditLogger.cs` | DEBUG 限定：`logs/progress-audit.jsonl` |
| 播放协调 | `Services/PlaybackCoordinator.cs` | 轮询、字幕帧、覆盖项优先级 |
| 歌词主服务 | `Services/Lyrics/LyricsService.cs` | 兜底链：LRCLIB → Netease → Local |
| 歌词搜索聚合 | `Services/Lyrics/LyricsSearchService.cs` | 多候选搜索 + 启动时探活 |
| 歌词本地搜索 | `Services/Lyrics/LocalLyricsSearchProvider.cs` | 本地库宽松匹配 |
| LRCLIB 客户端 | `Services/Lyrics/LrcLibClient.cs` | `/api/get` 精确 + `/api/search` 多候选 |
| 歌词同步引擎 | `Services/Lyrics/LyricsSyncEngine.cs` | `Load / LoadParsed / GetFrame` |
| 覆盖项持久化 | `Configuration/LyricsOverrideStore.cs` | trackKey → CandidateOrigin JSON |
| 曲目规范化键 | `Configuration/TrackKey.cs` | `{artist}||{album}||{name}` |
| 候选 UI 主窗口 | `Views/LyricsCandidatePickerWindow.xaml` | 单例 + Show/Hide |
| 候选对比列 | `Views/CandidateColumnView.xaml` | 单列：prev / curr / next 三行 |
| AppBar / Overlay | `Views/AppBarWindow.xaml(.cs)` / `Views/OverlayWindow.xaml(.cs)` | 主显示窗 |
| 播放快照状态 | `Services/PlaybackSnapshotState.cs` | 绝封快照锁（_isPlaying/_lastProgressMs/_lastSampleAt），轮询线程写 / UI 插值线程读 |
| 调试转储 | `Services/DebugDumpBuilder.cs` | 纯函数：同步排查快照格式化（输入由 `DebugDumpData` 提供） |
| Spotify 启动 | `Services/SpotifyLauncher.cs` | 打开曲目 URI，吞异常改记日志 |

## 4. 配置 / 存储路径

| 路径 | 内容 | 维护者 | 格式 |
|------|------|--------|------|
| `%LOCALAPPDATA%/ABLyrics/display-settings.json` | 外观样式（字体/颜色） | `DisplaySettingsStore` | JSON |
| `%LOCALAPPDATA%/ABLyrics/lyrics-behavior.json` | 歌词行为（缺失提示） | `LyricsBehaviorStore` | JSON |
| `%LOCALAPPDATA%/ABLyrics/lyrics-overrides.json` | 歌词版本覆盖项 | `LyricsOverrideStore` | JSON (WriteIndented, 含 version + overrides) |
| `%LOCALAPPDATA%/ABLyrics/playback-state.json` | 上次播放源 | `PlaybackStateStore` | JSON |
| `%APPDATA%/ABLyrics/lyrics/*.lrc` | 用户本地歌词库 | `LocalLyricsProvider` / `LocalLyricsSearchProvider` | LRC / 文本 |
| 应用根 `appsettings.json` | Spotify ClientId / Netease MusicU / LRCLIB UA | `ConfigurationLoader` | JSON |

## 5. 关键流程

### 5.1 启动

`App.OnStartup` → 加载 `appsettings.json` → 注册 **SMTC 播放源**（并**无条件装配** Spotify 增强器，开关由增强器内部运行时判断） → 构造 `PlaybackCoordinator`（注入 `LyricsSearchService` + `LyricsOverrideStore`） → 创建托盘 + AppBar → 后台 `ProbeAsync` 探活。

> `SystemMediaSessionReader` 构造时会同步等待 WinRT `RequestAsync()`，**必须在 UI/STA 线程构造**（`OnStartup` 满足）。

### 5.2 轮询与字幕帧

`PlaybackCoordinator` 每 **1 s**（`PollIntervalMs = 1000`）从本地 SMTC 取一次 `PlaybackState`；同时订阅源的 `SnapshotChanged` 事件。两条路径**统一收敛到 `ApplySnapshotAsync`** 串行处理：新曲目（`Track.Id` 变）触发 `LoadTrackAsync`，否则只更新 `UpdateLyricFrame(progressMs)`，同时触发 `ProgressMsChanged` 事件（候选选择窗口用）。

进度显示走 **UI 插值线程**（`TickInterpolation`，16ms）：以 SMTC 的 `LastUpdatedTime` 为起算点做 `Position + (now − LastUpdatedTime)` 精确插值；仅在播放时累加，超过 8s 未刷新则冻结在推算上限（不回退）。快照锁绝封在 `PlaybackSnapshotState`（轮询线程写 / 插值线程读）。

播放器连续 **2 次** null 快照才认定断开并清空 UI（单次 null 视为瞬断，不闪屏）。

### 5.3 歌词拉取

> 进度来源（SMTC）与歌词来源（LRCLIB/Netease/Local）**已完全解耦**：进度只来自本地系统媒体，与用哪个歌词源无关；Spotify API 不再参与进度，仅作可选元数据增强。

`LyricsService.FetchLyricsAsync` 兜底顺序：

- **覆盖项（来自 `lyrics-overrides.json`）凌驾其上**
- LRCLIB → Netease → Local

切歌时（`_loadedTrackId` 变）→ `PlaybackCoordinator.LoadTrackAsync` 先查 `_overrides`（启动时一次性从 JSON 加载到内存）→ 若命中则 `ILyricsService.FetchCandidateAsync(track, origin)` 直接喂主 `_syncEngine`；失败则移除该项并回退到 LRCLIB 兜底。

### 5.4 候选选择窗口

入口：

- 托盘右键「选择歌词版本…」
- AppBar 右键（共享托盘菜单）
- Overlay 右键

行为：单例 + Show/Hide；切换库下拉框触发 `LyricsSearchService.SearchAsync` 刷新候选列表；用户勾选 + 确认 → `PlaybackCoordinator.ApplyCandidateAsync(candidate)` 写盘 + 应用。

## 6. 测试约定

- xUnit `[Fact]` + `Assert.Equal/Null/Same/Contains/Empty/True/NotEmpty`
- 文件命名：`<Subject>Tests.cs`，与被测代码同名同层
- 不引入 Moq / NSubstitute；用 `sealed class Fake...` 手写替身
- `PlaybackCoordinator` / `LyricsService` / `LocalLyricsProvider` 是 `internal` 测试可见（通过 `InternalsVisibleTo`）
- 反射调用私有方法仅在确有需要时（`LoadTrackAsync` / `PollAsync` 这类）

## 7. 当前 WIP

歌词版本选择器窗口（2026-07-14 起）：

- 新增 `LyricsCandidate` / `CandidateOrigin` / `TrackKey` / `LyricsOverrideStore` / `ILyricsSearchService` / `LyricsSearchService` / `LocalLyricsSearchProvider`
- `LrcLibClient` 加 `SearchAsync` + `ProbeAsync`；`LocalLyricsProvider` 暴露 `BuildFileName` 为 `internal static`
- `LyricsService` 加 `FetchCandidateAsync`；`LyricsSyncEngine` 加 `LoadParsed`
- `PlaybackCoordinator` 加覆盖项优先级 + `ProgressMsChanged`/`CandidatePickerRequested` 事件 + `ApplyCandidateAsync`/`OpenCandidatePicker`
- 新窗口 `Views/LyricsCandidatePickerWindow.xaml(.cs)` + `Views/CandidateColumnView.xaml(.cs)`
- 托盘/AppBar/Overlay 右键菜单各加 "选择歌词版本…" 项

## 7.1 SMTC 主源改造（2026-09-16 起）

- `PlaybackSettings.ActiveSource` 固定 `"SystemMedia"`（旧值 `"Spotify"` 在 `PlaybackStateStore.Load/Save` 迁移）；新增 `SpotifyEnhanced`（默认 true）
- `TrackInfo.Id` 恒为 SMTC 合成 ID（`SmtcTrackKey.Compose`，换歌检测用，稳定）；Spotify 真实 ID 移至 `TrackInfo.SpotifyId`，经 `PlaybackCoordinator.GetCurrentSpotifyId()` 暴露（「打开 Spotify 曲目」与调试 dump 用）
- `SpotifyPlaybackSource` 已退出 source 角色（保留文件作回滚参考）

## 8. 常见任务入口

| 任务 | 路径 | 备注 |
|------|------|------|
| 改歌词主服务兜底链 | `Services/Lyrics/LyricsService.cs` | `FetchLyricsAsync` 顺序：覆盖项 > LRCLIB > Netease > Local |
| 改本地歌词库路径 | `Configuration/AppSettings.cs` (`Lyrics.LocalPath`) | 默认 `%APPDATA%/ABLyrics/lyrics` |
| 改播放进度来源 | `Services/Playback/IPlaybackSource.cs` + `SystemMediaPlaybackSource.cs` | 现为唯一实现（SMTC）；新源需实现接口并 `Register` 进 `App.OnStartup` |
| 改 Spotify 增强 | `Services/Playback/SpotifyTrackMetadataEnricher.cs` | 开关在设置页「播放来源」；门禁：开关开 + 已登录 + AUMID 含 Spotify + 曲名一致 |
| 改外观样式 | `Services/DisplaySettingsService.cs` + `Views/LyricsStyleApplier.cs` | 持久化在 `display-settings.json` |
| 修改歌词候选聚合 | `Services/Lyrics/LyricsSearchService.cs` + `ILyricsSearchService` | 同步 `AvailableSources` 与 `ProbeAsync` 字典 |
| 加新覆盖项来源类型 | `Models/LyricsCandidate.cs` (`CandidateOrigin`) + `Configuration/LyricsOverrideStore.cs` 的 `SerializeOrigin`/`DeserializeOrigin` | 三处 switch 都得加 |

## 9. 风险与注意

- `PlaybackCoordinator` 仍是唯一门面类（稳进型重构，不做类拆分）：快照锁已绝封入 `PlaybackSnapshotState`，调试转储已迁出 `DebugDumpBuilder`，但对外行为与事件语义不变。
- `PlaybackCoordinator.PollAsync` 在 UI 线程触发的事件必须 `Dispatcher.BeginInvoke` 后再访问 WPF 元素。
- `LrcLibClient` 是 `internal sealed`，测试通过 `internal LyricsSearchService(AppSettings, LrcLibClient)` 构造替身。
- WPF-UI 3.x：`FluentWindow` / `Card` / `NavigationView` / `ToggleSwitch` 均在 `http://schemas.lepo.co/wpfui/2022/xaml`。
- 不要修改 `LyricsSyncEngine.Load` 的语义；`LoadParsed` 是给"已解析"路径用的，调用方负责 Parse。