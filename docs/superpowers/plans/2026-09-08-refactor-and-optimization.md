# SpotLyrics 重构与优化 Implementation Plan

> **For agentic workers:** REQUIRED: Use superpowers:subagent-driven-development (if subagents available) or superpowers:executing-plans to implement this plan. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 减少项目初期 vibe_coding 遗留的错漏——清理测试阻塞调用、重复代码与吞异常，并优化 `PlaybackCoordinator` 内部结构（状态对象封装锁 + 抽纯函数），全程保持架构稳定。

**Architecture:** 稳进型。`PlaybackCoordinator` 保持唯一门面类不做大拆；阶段 1 做低风险清理，阶段 2 抽出 `PlaybackSnapshotState`（封锁快照）+ `DebugDumpBuilder`（纯函数）。每步保持"构建绿 + 测试绿"。

**Tech Stack:** .NET 8 / WPF / xUnit（无 Moq，手写 `sealed class Fake...` 替身，`internal` 通过 `InternalsVisibleTo` 可见）。

**Worktree:** `E:\MyProjects\SpotLyrics\.worktrees\refactor-optimize`（分支 `refactor/optimize`）

---

## Chunk 1: 阶段 1.1 测试阻塞调用改 async

### Task 1: 消除构建警告 xUnit1031（阻塞 async → 改 await）

**Files:**
- Modify: `tests/ABLyrics.App.Tests/LocalLyricsProviderTests.cs`
- Modify: `tests/ABLyrics.App.Tests/PlaybackCoordinatorActiveSourceTests.cs`
- Modify: `tests/ABLyrics.App.Tests/PlaybackCoordinatorConnectTests.cs`

**背景：** 构建 38 条警告全部是 xUnit1031。涉及 `.Result`/`.Wait()`/`.GetAwaiter().GetResult()` 共 31 处（LocalLyricsProviderTests 19、ActiveSourceTests 8、ConnectTests 4）。

- [x] **Step 1: 定位所有阻塞调用**

在 worktree 内运行：
```bash
cd E:\MyProjects\SpotLyrics\.worktrees\refactor-optimize
Get-ChildItem tests -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } `
  | Select-String -Pattern '\.Result\b|\.Wait\(|\.GetAwaiter\(\)\.GetResult\(\)'
```
Expected: 列出 31 条高亮行，分布在上述 3 个文件。

- [x] **Step 2: 逐个改成 await**

**铁律（C# async 测试改造规则）：**
- 若测试方法签名是 `void` 且调用了 `.Result` → 改为 `async Task` 方法 + `.Result` 前的表达式加 `await`。
- 若调用链包含 `Async()` 返回 `Task`/`Task<T>` → `xxx.Result` → `await xxx`。
- 若表达式形如 `X.GetAwaiter().GetResult()` → 提取变量后 `await X`。
- 不能简单加 `await` 的场景（如 lambda 内同步依赖）需人工判断，必要时用 `X.ConfigureAwait(false)` 不适用——测试默认无同步上下文，直接 `await` 即可。

**逐文件示例（LocalLyricsProviderTests.cs，模式）**：
```csharp
// 改前：var r = provider.LoadAsync(...).GetAwaiter().GetResult();
// 改后：
var r = await provider.LoadAsync(...);
```
并同步把方法签名 `public void X()` → `public async Task X()`。

- [x] **Step 3: 运行测试确认仍全绿**

```bash
dotnet build ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 6
```
Expected: `0 个错误`，且 xUnit1031 警告消失（应为 0 警告）。

```bash
dotnet test ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 3
```
Expected: `已通过!` 245 全绿。

- [x] **Step 4: Commit**

```bash
git add tests/ABLyrics.App.Tests/
git commit -m "test: 测试阻塞 async 调用改 await，消除 xUnit1031 警告"
```

---

## Chunk 2: 阶段 1.2 + 1.3 清理

### Task 2: 抽取重复的 OpenSpotifyTrack

**Files:**
- Create: `src/ABLyrics.App/Services/SpotifyLauncher.cs`
- Modify: `src/ABLyrics.App/Views/AppBarWindow.xaml.cs`（`OpenSpotifyTrack` 方法）
- Modify: `src/ABLyrics.App/Views/OverlayWindow.xaml.cs`（`OpenSpotifyTrack` 方法）

**背景：** AppBarWindow 与 OverlayWindow 各有一段几乎相同的 `Process.Start("spotify:track:"+id)` try/catch。

- [x] **Step 1: 创建 SpotifyLauncher 服务**

创建 `src/ABLyrics.App/Services/SpotifyLauncher.cs`：
```csharp
using System.Diagnostics;

namespace ABLyrics.App.Services;

/// <summary>打开 Spotify 曲目 URI。静默失败改为记录日志（原为吞异常）。</summary>
public static class SpotifyLauncher
{
    public static void OpenTrack(string? trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return;
        try
        {
            Process.Start(new ProcessStartInfo("spotify:track:" + trackId) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 不再静默：记录日志便于排查（如 Spotify 未安装时 UseShellExecute 抛异常）
            Debug.WriteLine($"[SpotifyLauncher] 打开曲目失败: {trackId} - {ex.Message}");
        }
    }
}
```

- [x] **Step 2: 改造两处调用点**

`AppBarWindow.xaml.cs` 的 `OpenSpotifyTrack()` 方法体替换为：
```csharp
private void OpenSpotifyTrack()
{
    SpotifyLauncher.OpenTrack(_coordinator.GetCurrentTrackId());
}
```
`OverlayWindow.xaml.cs` 的 `OpenSpotifyTrack()` 方法体替换为同样一行（内部使用各自的 `_coordinator` 字段）。

删除原 try/catch 块。若 `using System.Diagnostics;` 因此变为未使用 → 移除。

- [x] **Step 3: 构建 + 测试**

```bash
dotnet build ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 6
```
Expected: 0 错误，无新增警告。

```bash
dotnet test ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 3
```
Expected: 245 全绿。

- [x] **Step 4: Commit**

```bash
git add src/ABLyrics.App/Services/SpotifyLauncher.cs src/ABLyrics.App/Views/AppBarWindow.xaml.cs src/ABLyrics.App/Views/OverlayWindow.xaml.cs
git commit -m "refactor: 抽取 SpotifyLauncher 消除重复代码，吞异常改记录日志"
```

### Task 3: 处置 LocalLyricsSearchProvider 的吞异常

**Files:**
- Modify: `src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs:83`

- [x] **Step 1: 读取上下文确认语义**

```bash
(Get-Content src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs)[70..95]
```
Expected: 确认 `catch { continue; }` 是"某文件解析失败跳过该文件，继续下一个"。

- [x] **Step 2: 加注释说明 + 记录日志**

把 `catch { continue; }` 改为带注释与日志的版本（保持 continue 语义）：
```csharp
catch (Exception ex)
{
    // 单个文件解析失败（编码/格式异常）：跳过该文件继续下一个，不影响整个搜索。
    Debug.WriteLine($"[LocalLyricsSearchProvider] 跳过无法解析的歌词文件: {ex.Message}");
    continue;
}
```
若该文件无 `using System.Diagnostics;`，补充。

- [x] **Step 3: 构建 + 测试**

```bash
dotnet build ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 6
dotnet test ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 3
```
Expected: 0 错误，245 全绿。

- [x] **Step 4: Commit**

```bash
git add src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs
git commit -m "refactor: LocalLyricsSearchProvider 吞异常补注释与日志"
```

---

## Chunk 3: 阶段 2A 抽 PlaybackSnapshotState

### Task 4: 抽出快照状态对象（封装锁）

**Files:**
- Create: `src/ABLyrics.App/Services/PlaybackSnapshotState.cs`
- Modify: `src/ABLyrics.App/Services/PlaybackCoordinator.cs`
- Test: `tests/ABLyrics.App.Tests/PlaybackSnapshotStateTests.cs`（新建）

**背景（关键风险点）：** `_stateLock` 保护的快照字段（`_isPlaying`/`_lastProgressMs`/`_lastSampleAt`/以及进度的读取 `GetInterpolatedProgressMs`/`SnapshotCurrentTrack`）是并发脆弱位置，也是测试反射调用热点。抽取必须**保持锁内不触发 UI 事件的铁律**，并逐步迁移、每步跑测试。

- [x] **Step 1: 先写 PlaybackSnapshotState 的失败测试**

创建 `tests/ABLyrics.App.Tests/PlaybackSnapshotStateTests.cs`，覆盖：
- `UpdateSample(isPlaying, progressMs)` 更新后 `GetInterpolatedProgressMs(elapsedSinceSampleMs)` 正确插值
- `IsPlaying` 读取一致
- 并发读写无异常（可选，简单组装）

参考现有 `PlaybackCoordinator` 中 `GetInterpolatedProgressMs` 的插值公式（先读源码 line 971-1001 确认）：

先读：
```bash
(Get-Content src/ABLyrics.App/Services/PlaybackCoordinator.cs)[970..1001]
```

- [x] **Step 2: 运行测试确认失败**

```bash
dotnet test ABLyrics.sln --filter "FullyQualifiedName~PlaybackSnapshotStateTests" -v q 2>&1 | Select-Object -Last 5
```
Expected: FAIL（PlaybackSnapshotState 不存在）。

- [x] **Step 3: 实现 PlaybackSnapshotState**

创建 `src/ABLyrics.App/Services/PlaybackSnapshotState.cs`：
```csharp
namespace ABLyrics.App.Services;

/// <summary>
/// 播放进度/播放中状态快照，自带锁封闭跨线程读写。
/// 轮询线程（System.Timers.Timer）写、UI 插值线程（DispatcherTimer）读。
/// 铁律：本类内获取状态/更新样本绝不触发 UI 事件或阻塞回调，事件一律锁外触发。
/// </summary>
public sealed class PlaybackSnapshotState
{
    private readonly object _lock = new();

    private bool _isPlaying;
    private long _lastProgressMs;
    private DateTimeOffset _lastSampleAt = DateTimeOffset.UtcNow;

    /// <summary>更新一次采样（轮询线程调用）。</summary>
    public void UpdateSample(bool isPlaying, long progressMs, DateTimeOffset now)
    {
        lock (_lock)
        {
            _isPlaying = isPlaying;
            _lastProgressMs = progressMs;
            _lastSampleAt = now;
        }
    }

    /// <summary>读取当前播放中状态。返回变化前值由调用方在锁外判等并触发事件。</summary>
    public bool ReadIsPlaying()
    {
        lock (_lock) { return _isPlaying; }
    }

    /// <summary>基于最近采样与插值公式计算当前进度（UI 插值线程调用）。</summary>
    public long GetInterpolatedProgressMs(long elapsedSinceSampleMs)
    {
        lock (_lock)
        {
            return _lastProgressMs + (long)(elapsedSinceSampleMs * (_isPlaying ? 1 : 0));
        }
    }
}
```

> **重要：实现必须与现有 `GetInterpolatedProgressMs` 语义完全一致。** 先读源码 line 971-1001 的真实插值公式（含 `_lastSampleAt` 时间差计算），把实际公式搬进来，不要照抄上面占位。测试也要按真实公式断言。

> 注（实施）：真实插值公式依赖 `_syncOffsetMs`（UI 配置，非并发热点）与 `PollIntervalMs*4` 钳制。`PlaybackSnapshotState.GetInterpolatedProgressMs(elapsed, syncOffsetMs, clampMs)` 用参数注入这两项，保持快照对象纯状态职责，忠实复刻原公式（非播放 clamp 0 / 播放插值+钳制）。

- [x] **Step 4: 运行测试确认通过**

```bash
dotnet test ABLyrics.sln --filter "FullyQualifiedName~PlaybackSnapshotStateTests" -v q 2>&1 | Select-Object -Last 5
```
Expected: PASS。

- [x] **Step 5: 迁移 PlaybackCoordinator 使用该状态对象**

把 `PlaybackCoordinator` 中：
- 字段 `_isPlaying`/`_lastProgressMs`/`_lastSampleAt` 与相关 `lock(_stateLock)` 快照块 → 替换为 `PlaybackSnapshotState _snapshotState` 实例的调用。
- `GetInterpolatedProgressMs` → 委托给 `_snapshotState.GetInterpolatedProgressMs`。
- `SnapshotCurrentTrack` 中依赖的进度字段 → 从状态对象读取。

**关键约束（铁律）：**
- **锁外触发事件**：轮询线程 `IsPlayingChanged`/`IsPlaying` 状态变化的判等与事件触发必须在锁外完成，调用前先 `ReadIsPlaying()` 读旧值比较。
- `_stateLock` 可能仍被其它字段使用 → **保留 `_stateLock` 不动**，只把"快照三字段"迁出；不要删除可能仍在用的锁。逐个确认每个 `lock(_stateLock)` 块里还有没有其它字段。

- [x] **Step 6: 全量测试**

```bash
dotnet build ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 6
dotnet test ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 3
```
Expected: 0 错误，245 全绿。（如因迁移导致个别反射测试调整，同步修改并保持全绿。）

- [x] **Step 7: Commit**

```bash
git add src/ABLyrics.App/Services/PlaybackSnapshotState.cs src/ABLyrics.App/Services/PlaybackCoordinator.cs tests/ABLyrics.App.Tests/PlaybackSnapshotStateTests.cs
git commit -m "refactor: 抽取 PlaybackSnapshotState 封装快照锁，保持死锁铁律"
```

> 注（实施）：迁移时 3 个反射测试（LoadLyricsAsyncMatrixTests.SetPlayingProgress 与 PlaybackCoordinatorOverrideTests 两处）通过反射直接 SetValue 到已删除的 _isPlaying/_lastProgressMs/_lastSampleAt 字段导致 NRE，已改为反射取得 _snapshotState 并调用其 public UpdateSample。全量 251 测试（含 6 新增）全绿。

---

## Chunk 4: 阶段 2B 抽 DebugDumpBuilder（纯函数）

### Task 5: 抽出调试转储纯函数

**Files:**
- Create: `src/ABLyrics.App/Services/DebugDumpBuilder.cs`
- Modify: `src/ABLyrics.App/Services/PlaybackCoordinator.cs`（`TryBuildLyricsDebugDump`/`AppendOriginDebug` 迁移）
- Test: `tests/ABLyrics.App.Tests/DebugDumpBuilderTests.cs`（新建）

**背景：** `TryBuildLyricsDebugDump`(line 193) 与 `AppendOriginDebug`(line 292) 是无状态纯函数，抽取风险极低。

- [x] **Step 1: 先读源码确认纯函数边界**

```bash
(Get-Content src/ABLyrics.App/Services/PlaybackCoordinator.cs)[193..345]
```
Expected: 确认方法只依赖入参（不访问实例字段则纯函数；若访问字段需把依赖作为参数传入）。

- [x] **Step 2: 写失败测试**

创建 `tests/ABLyrics.App.Tests/DebugDumpBuilderTests.cs`，覆盖 `TryBuildLyricsDebugDump`/`AppendOriginDebug` 的输入→输出格式。

- [x] **Step 3: 运行确认失败**

```bash
dotnet test ABLyrics.sln --filter "FullyQualifiedName~DebugDumpBuilderTests" -v q 2>&1 | Select-Object -Last 5
```

- [x] **Step 4: 实现 DebugDumpBuilder 静态纯函数**

创建 `src/ABLyrics.App/Services/DebugDumpBuilder.cs`，把两个方法以静态纯函数形式搬入。签名按实际依赖设计（依赖的字段作为参数传入）。

- [x] **Step 5: 迁移 PlaybackCoordinator 调用**

`TryBuildLyricsDebugDump`/`AppendOriginDebug` 改为调用 `DebugDumpBuilder`（保持对外行为与返回字符串格式不变）。

- [x] **Step 6: 全量测试**

```bash
dotnet build ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 6
dotnet test ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 3
```
Expected: 0 错误，245 全绿。

- [x] **Step 7: Commit**

```bash
git add src/ABLyrics.App/Services/DebugDumpBuilder.cs src/ABLyrics.App/Services/PlaybackCoordinator.cs tests/ABLyrics.App.Tests/DebugDumpBuilderTests.cs
git commit -m "refactor: 抽 DebugDumpBuilder 纯函数，隔离调试转储逻辑"
```

> 注（实施）：TryBuildLyricsDebugDump 依赖大量实例状态，非严格纯函数。建 DebugDumpData record 承载全部输入（candidate/track/进度快照/显示行/来源），DebugDumpBuilder.TryBuild(data) 成为可单测纯函数；FormatClock/FormatLrcTag/AppendOriginDebug 一并迁入。
> 全量 260 测试（含 9 debugdump 新增）绿。跑全量时观察到 2 个既有 flaky（LocalSource_BehaviorOff_StillTracksInDedupSet 与 ApplyCandidateAsync_LoadedCandidate_DrivesEngineGetFrame），单跑与重跑全绿，与本次改动无关。

---

## Chunk 5: 收尾

### Task 6: 最终验证 + 更新文档

- [x] **Step 1: 全量构建 + 测试**

```bash
dotnet build ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 6
dotnet test ABLyrics.sln -v q --nologo 2>&1 | Select-Object -Last 3
```
Expected: 0 错误 / 0 警告，245 全绿。

- [x] **Step 2: 记录重构结果到 docs/AGENT_CONTEXT.md**

更新 `docs/AGENT_CONTEXT.md`：
- 模块清单新增 `PlaybackSnapshotState` / `DebugDumpBuilder` / `SpotifyLauncher`。
- 说明 `PlaybackCoordinator` 仍是门面，快照锁已封装。

- [x] **Step 3: 最终 Commit**

```bash
git add docs/AGENT_CONTEXT.md
git commit -m "docs: 记录重构后模块清单"
```

- [x] **Step 4: 汇总验证报告给用户**

报告：构建/测试结果、各阶段 commit、死锁铁律是否保留、外部行为无回归。
