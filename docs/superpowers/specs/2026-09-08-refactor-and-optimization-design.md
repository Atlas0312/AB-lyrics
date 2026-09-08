# SpotLyrics 重构与优化设计

> 日期：2026-09-08
> 目标：减少项目初期 vibe_coding 遗留的错漏，提升结构清晰度与可维护性
> 核心约束：**架构以稳为主，工作量不是问题**

## 背景与目标

项目由 AI 辅助开发推进（已走 specs/plans 流程，代码质量整体良好），但仍存在结构性与局部性债务：

- 核心 `PlaybackCoordinator.cs`（1059 行）为"上帝类"，糅合播放源生命周期、状态快照、歌词加载、轮询调度、覆盖项解析、调试转储等多重职责。
- 测试存在 31 处阻塞式调用（`.Result`/`.Wait()`/`.GetAwaiter().GetResult()`），触发 xUnit1031 警告并埋下死锁/异步掩盖隐患。
- 存在重复代码（`OpenSpotifyTrack` 在 AppBarWindow 与 OverlayWindow 各一份）。
- 存在静默吞异常（`Process.Start` 的 `catch { }` 2 处；`LocalLyricsSearchProvider.cs:83` 的 `catch { continue; }`）。

### 基线（已确认）

- 构建：0 错误；36 条警告全部来自测试项目（xUnit1031）。
- 测试：245 全部通过。
- git：干净，无未提交改动。
- 每步重构保持"构建绿 + 测试绿"作为安全网。

### 关键背景：测试对 `PlaybackCoordinator` 高度耦合

5 个测试文件大量引用 `PlaybackCoordinator`，且存在 **43 处反射**调用其私有方法（`PollAsync`/`LoadTrackAsync`/`LoadLyricsAsync` 等）。这决定了重构必须**优先稳、避免大拆**——大拆会让私有实现被当作公共契约的测试大面积失效，风险与工作量不成比例。

## 架构决策：稳进型

`PlaybackCoordinator` **保持为唯一门面类**（名字、公共 API、事件、INotifyPropertyChanged 契约均不变），不做"拆成多个类"的大动作。真正的价值通过**内部结构清晰化**达成：

1. **状态对象封装锁**（`PlaybackSnapshotState`）：封闭并发最脆弱的快照读写，自带锁。
2. **抽纯函数**（`DebugDumpBuilder`）：无状态，极低风险。

彻底型（拆 `PlaybackSessionController` / `LyricsLoadOrchestrator`）作为**后置可选项**，不在本期范围，避免高测试返工。

## 阶段 1：低风险清理

### 1.1 测试阻塞调用改 async

- 位置：`LocalLyricsProviderTests`(19)、`PlaybackCoordinatorActiveSourceTests`(8)、`PlaybackCoordinatorConnectTests`(4)。
- 动作：`.Result`/`.Wait()`/`.GetAwaiter().GetResult()` → `await`，测试方法签名改 `async Task`。
- 收益：消掉全部 xUnit1031 构建警告；消除 UI 上下文死锁隐患；测试更贴合真实异步行为。
- 验证：`dotnet build` 0 警告；`dotnet test` 全绿。

### 1.2 抽取重复的 `OpenSpotifyTrack`

- 位置：`AppBarWindow.xaml.cs` 与 `OverlayWindow.xaml.cs` 各一份几乎相同的 `Process.Start("spotify:track:...")` try/catch。
- 动作：抽到共享公共服务（如 `SpotifyLauncher`），两处调用。
- 验证：两窗口"打开 Spotify 曲目"行为不变。

### 1.3 吞异常处置

- `Process.Start` 的 `catch { }`（2 处）→ 记录日志，不再静默。
- `LocalLyricsSearchProvider.cs:83` 的 `catch { continue; }` → 确认语义为"跳过单个无法解析文件"，补充注释/日志。
- 验证：行为不变，仅提高可观测性。

## 阶段 2：`PlaybackCoordinator` 内部结构优化（稳进）

### A. 抽 `PlaybackSnapshotState`（状态对象封装锁）

- 职责：封闭被 `_stateLock` 保护的快照字段（`_isPlaying`/`_lastProgressMs`/`_lastSampleAt`/`_loadedTrackId`/`_trackDurationMs`/`_trackAlbum` 等）+ `GetInterpolatedProgressMs` + `SnapshotCurrentTrack`。
- 自带锁，统一读写入口，保留现有死锁铁律（临界区内不得触发会阻塞 UI 的事件，事件锁外触发）。
- 测试影响：这些字段/方法是反射调用热点，需同步调整测试，是本阶段风险最高点，须逐步迁移并持续跑测试。

### B. 抽 `DebugDumpBuilder`（纯函数）

- 职责：`TryBuildLyricsDebugDump` + `AppendOriginDebug`。
- 无状态纯函数，极低风险。
- 测试影响：几乎无。

### C. 冗余：`PlaybackCoordinator` 保持门面

- 保留：对外公共 API、轮询调度（`PollAsync`）、事件转发、属性绑定。
- 不拆 `PlaybackSessionController` / `LyricsLoadOrchestrator`（留作后置）。

## 验证策略

- 每步完成后 `dotnet build`（0 新警告）+ `dotnet test`（245 全绿）。
- 阶段 2 内部结构迁移按"小步"推进，单次改动后立即验证。

## 不在范围（后置可选项）

- 拆分 `PlaybackSessionController` / `LyricsLoadOrchestrator` 为独立类（高测试返工）。
- Code-behind 业务逻辑全面抽取（`StyleSettingsWindow.xaml.cs` 467 行、`LyricsCandidatePickerWindow.xaml.cs` 428 行、`App.xaml.cs` 387 行）。

## 成功标准

- 构建 0 错误、0 新增警告（阶段 1 后测试项目亦可为 0 警告）。
- 245 测试全绿，且阶段 1.1 后不再依赖阻塞式 async 调用。
- `PlaybackCoordinator` 内部结构清晰，锁状态封闭，纯函数独立可测。
- 外部行为（窗口、歌词加载、播放源切换、覆盖项、本地缺失提示）无回归。
