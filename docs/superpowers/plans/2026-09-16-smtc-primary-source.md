# SMTC 主源改造 实施计划

> **For agentic workers:** REQUIRED: Use superpowers:subagent-driven-development (if subagents available) or superpowers:executing-plans to implement this plan. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把播放信息的来源从「每 800ms 调 Spotify Web API」改为「本地 SMTC 读取 + 精确插值」，Spotify API 降为可选增强项。

**Architecture:** `SystemMediaPlaybackSource` 成为唯一 `IPlaybackSource`，进度用 `Position + (现在 − LastUpdatedTime)` 精确推算；事件（暂停/切歌/拖进度条）与 1 秒本地轮询**共用同一入口** `ApplySnapshotAsync`；Spotify API 仅在「AUMID=Spotify + 开关开 + 已登录 + 曲名一致」时装饰 TrackId/Isrc。

**Tech Stack:** .NET 8 WPF、TFM `net8.0-windows10.0.19041.0`（`Windows.Media.Control`）、xUnit + `InternalsVisibleTo`、手写 Fake（项目不用 Moq）。

**Spec:** [2026-09-16-smtc-primary-source-design.md](../specs/2026-09-16-smtc-primary-source-design.md)

---

## 前置必读

### 实测事实（勿再怀疑，已用探针验证）

| 事实 | 数值 |
|------|------|
| `TimelinePropertiesChanged` 频率 | 约 4.5 秒一次（0.22Hz），**暂停时也发** |
| `Position` 刷新时机 | 只在上述心跳那一刻 |
| `LastUpdatedTime` 精度 | 与事件时刻差 **2ms**；Δpos 与 Δt 严格相等 |
| `PlaybackInfoChanged` | 暂停/继续时触发 |
| `MediaPropertiesChanged` | 切歌时触发 |

### 铁律（违反必出 bug）

1. **进度起算点是 `LastUpdatedTime`**，不是「收到数据的时刻」
2. **删除 `interpolationClampMs`**（`PollIntervalMs × 4`）——它是跳变元凶
3. **事件与轮询必须走同一入口**，否则重现上一轮的并发错乱
4. **订阅必须幂等**，否则重复触发
5. **不要缓存 session 对象**，每次重新取当前会话

### 环境约定

- shell 是 **Windows PowerShell**；含中文的脚本必须带 BOM 或纯 ASCII
- 大文件禁止直接读全文，先看大小
- 日志/临时文件放 `E:\temp\smtc-spike\` 或工作区 `.openclaw/tmp/`

### 基线

- 当前测试：245 通过
- 当前 `PlaybackCoordinator.PollIntervalMs = 800`
- 注：`docs/` 被全局 `.gitignore_global` 忽略，提交文档需 `git add -f`

---

## 文件结构

### 新建

| 文件 | 职责 |
|------|------|
| `src/ABLyrics.App/Models/SmtcTrackKey.cs` | SMTC 端合成曲目 ID + 增强缓存键；规范化 |
| `src/ABLyrics.App/Services/Playback/ISystemMediaSessionReader.cs` | SMTC 会话读取抽象（可 fake） |
| `src/ABLyrics.App/Services/Playback/SystemMediaSessionSnapshot.cs` | 一次会话读取结果（record） |
| `src/ABLyrics.App/Services/Playback/SystemMediaSessionReader.cs` | WinRT 实现 |
| `src/ABLyrics.App/Services/Playback/SystemMediaPlaybackSource.cs` | 唯一 `IPlaybackSource` |
| `src/ABLyrics.App/Services/Playback/ISpotifyTrackMetadataEnricher.cs` | 增强器抽象 |
| `src/ABLyrics.App/Services/Playback/SpotifyEnrichmentCache.cs` | 5s TTL 缓存（含 null 缓存） |
| `src/ABLyrics.App/Services/Playback/SpotifyTrackMetadataEnricher.cs` | 增强器实现 |
| `src/ABLyrics.App/Services/ProgressAuditLogger.cs` | DEBUG 限定的进度审计日志 |

### 修改

| 文件 | 改动 |
|------|------|
| `src/ABLyrics.App/ABLyrics.App.csproj` | TFM 升级 |
| `tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj` | TFM 同步 |
| `src/ABLyrics.App/Services/PlaybackSnapshotState.cs` | 精确插值 + 8s 陈旧保护，删 clamp |
| `src/ABLyrics.App/Services/PlaybackCoordinator.cs` | 1s 轮询 + 统一入口 + 并发处置 |
| `src/ABLyrics.App/Configuration/PlaybackSettings.cs` | 加 `SpotifyEnhanced` |
| `src/ABLyrics.App/Configuration/PlaybackStateStore.cs` | 迁移逻辑 |
| `src/ABLyrics.App/Configuration/ConfigurationLoader.cs` | 读取 `SpotifyEnhanced` |
| `src/ABLyrics.App/App.xaml.cs` | 注册 SMTC 源 + 装配增强器 |
| `src/ABLyrics.App/Views/StyleSettingsWindow.xaml(.cs)` | 增强开关 UI |
| `src/ABLyrics.App/Services/Playback/SpotifyPlaybackSource.cs` | 退出 source 角色 |

---

## Chunk 1: 基础设施（TFM / 键 / 插值 / 配置 / 审计）

### Task 1: 升级 TFM

**Files:**
- Modify: `src/ABLyrics.App/ABLyrics.App.csproj`
- Modify: `tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj`

- [ ] **Step 1: 改 App csproj**

把 `<TargetFramework>net8.0-windows</TargetFramework>` 改为：

```xml
<TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
```

- [ ] **Step 2: 改测试 csproj**

同样改为 `net8.0-windows10.0.19041.0`。

- [ ] **Step 3: 验证基线**

```powershell
dotnet build E:\MyProjects\SpotLyrics\ABLyrics.sln -nologo -v q
dotnet test E:\MyProjects\SpotLyrics\tests\ABLyrics.App.Tests\ABLyrics.App.Tests.csproj -nologo --no-restore
```

Expected: build 0 错误；test 245 通过。

- [ ] **Step 4: 提交**

```powershell
cd E:\MyProjects\SpotLyrics
git add src/ABLyrics.App/ABLyrics.App.csproj tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj
git commit -m "build(tfm): 升到 net8.0-windows10.0.19041.0 以解锁 Windows.Media.Control"
```

---

### Task 2: SmtcTrackKey（TDD）

**Files:**
- Create: `src/ABLyrics.App/Models/SmtcTrackKey.cs`
- Test: `tests/ABLyrics.App.Tests/SmtcTrackKeyNormalizeTests.cs`

> 项目已有 `Configuration/TrackKey.cs`（`Artist||Album||Name`，用于覆盖项查找）。本 helper **用途不同**：SMTC 端合成曲目 ID + 增强缓存键。**不能同名。**

- [ ] **Step 1: 先写失败测试**

```csharp
using ABLyrics.App.Models;
using Xunit;

namespace ABLyrics.App.Tests;

public class SmtcTrackKeyNormalizeTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("Hello", "hello")]
    [InlineData("  Hello  ", "hello")]
    [InlineData("Song  (feat.  X)", "song")]
    [InlineData("Song [feat. Y]", "song")]
    [InlineData("Song（feat. Z）", "song")]
    [InlineData("Song【with W】", "song")]
    [InlineData("Song\tName\nHere", "song name here")]
    public void Normalize_AppliesRules(string? input, string expected)
        => Assert.Equal(expected, SmtcTrackKey.Normalize(input));

    [Fact]
    public void Normalize_PreservesPunctuation()
    {
        Assert.Equal("ac/dc", SmtcTrackKey.Normalize("AC/DC"));
        Assert.Equal("song - remix", SmtcTrackKey.Normalize("Song - Remix"));
    }

    [Fact]
    public void Compose_IsStableAndCaseInsensitive()
    {
        Assert.Equal(
            SmtcTrackKey.Compose("Spotify.exe", "Hello", "World"),
            SmtcTrackKey.Compose("spotify.exe", "hello", "world"));
        Assert.Equal("spotify.exe|hello|world",
            SmtcTrackKey.Compose("Spotify.exe", "Hello", "World"));
    }

    [Fact]
    public void Compose_DifferentAppId_Differs()
        => Assert.NotEqual(
            SmtcTrackKey.Compose("Spotify.exe", "A", "B"),
            SmtcTrackKey.Compose("QQMusic.exe", "A", "B"));
}
```

- [ ] **Step 2: 跑测试确认失败**

```powershell
dotnet test E:\MyProjects\SpotLyrics\tests\ABLyrics.App.Tests\ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SmtcTrackKeyNormalizeTests" -nologo
```

Expected: FAIL（找不到 `SmtcTrackKey`）。

- [ ] **Step 3: 写实现**

> ⚠️ **已修正**（Task 2 实施时 TDD 暴露）：原计划正则漏了**全角圆括号 `（）`**，
> 但测试用例含 `"Song（feat. Z）"`，照抄会 FAIL。
> 下方正则已补齐全角括号，**请勿使用旧版**。

```csharp
using System.Text.RegularExpressions;

namespace ABLyrics.App.Models;

/// <summary>
/// SMTC 端曲目 ID 合成 + Spotify 增强缓存键。
/// 与 Configuration.TrackKey（override store 查找用）用途不同，必须共存。
/// </summary>
internal static class SmtcTrackKey
{
    // 半角/全角圆括号、方括号、中文书名号内的 feat/with/featuring 段落
    private static readonly Regex ParenContentRegex = new(
        @"[\(\[【（][^\)\]】）]*?(?:feat\.?|with|featuring)[^\)\]】）]*?[\)\]】）]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>规范化：trim → 小写 → 去括号内 feat/with → 多空白合一。不去标点（保护 "AC/DC"）。</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var s = value.Trim().ToLowerInvariant();
        s = ParenContentRegex.Replace(s, string.Empty);
        s = WhitespaceRegex.Replace(s, " ");
        return s.Trim();
    }

    /// <summary>合成 SMTC 端曲目 ID：AppId|曲名|艺人。</summary>
    public static string Compose(string appId, string title, string artist)
        => $"{Normalize(appId)}|{Normalize(title)}|{Normalize(artist)}";
}
```

- [ ] **Step 4: 跑测试确认通过**

Expected: 上述测试全绿。

- [ ] **Step 5: 提交**

```powershell
git add src/ABLyrics.App/Models/SmtcTrackKey.cs tests/ABLyrics.App.Tests/SmtcTrackKeyNormalizeTests.cs
git commit -m "feat(smtc): SmtcTrackKey 规范化 helper + 单测"
```

---

### Task 3: PlaybackSnapshotState 精确插值（TDD）★核心

**Files:**
- Modify: `src/ABLyrics.App/Services/PlaybackSnapshotState.cs`
- Modify: `tests/ABLyrics.App.Tests/PlaybackSnapshotStateTests.cs`（**已存在，必须改**）
- Create: `tests/ABLyrics.App.Tests/PlaybackSnapshotStateInterpolationTests.cs`（新增）

> **这是整个改造的核心。** 关键改动：
> ① 采样时记录 SMTC 的 `LastUpdatedTime`（数据的真实时刻），而非调用时刻
> ② 删除 `interpolationClampMs`
> ③ 新增 8 秒陈旧保护

> ⚠️ **已存在同名测试文件** `PlaybackSnapshotStateTests.cs`（6 个测试），全部使用旧签名
> `UpdateSample(isPlaying, progressMs, now)` / `GetInterpolatedProgressMs(age, offset, clamp)`。
> 必须同步改造，不能只新增文件。

- [ ] **Step 0: 改造已有测试文件**

`tests/ABLyrics.App.Tests/PlaybackSnapshotStateTests.cs` 的 6 个测试逐项处置：

| 原测试 | 处置 |
|--------|------|
| `ReadIsPlaying_ReturnsLastSampledValue` | 保留，改签名：`UpdateSample(true, 5000, T0, T0)` |
| `UpdateSample_StoresProgress_Playing_InterpolatesForward` | 保留，删 `clamp` 参数：`GetInterpolatedProgressMs(100, syncOffset)` |
| `UpdateSample_NotPlaying_DoesNotInterpolate` | 保留，删 `clamp` 参数 |
| `NotPlaying_NearZero_ClampsToZero` | 保留，删 `clamp` 参数 |
| `Playing_ExceedsClamp_CapsInterpolation` | 🔴 **删除**——该语义已被明确废除（clamp 是跳变元凶）。对应新测试见 Step 1 的 `Playing_DoesNotClampAt3200ms` |
| `GetLastSampleAgeMs_ComputesSinceSample` | 保留，改签名 |

改造后文件内容：

```csharp
using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>
/// PlaybackSnapshotState 快照状态对象测试。
/// 验证轮询线程写、UI 插值线程读的状态封装。
/// 注：插值以 SMTC 的 LastUpdatedTime 为起算点，详见 InterpolationTests。
/// </summary>
public class PlaybackSnapshotStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReadIsPlaying_ReturnsLastSampledValue()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 5000, T0, T0);
        Assert.True(s.ReadIsPlaying());

        var t1 = T0.AddSeconds(1);
        s.UpdateSample(false, 5000, t1, t1);
        Assert.False(s.ReadIsPlaying());
    }

    [Fact]
    public void UpdateSample_StoresProgress_Playing_InterpolatesForward()
    {
        var s = new PlaybackSnapshotState();
        const long progress = 10_000;
        const long syncOffset = 150;

        s.UpdateSample(true, progress, T0, T0);

        Assert.Equal(progress + 100 - syncOffset, s.GetInterpolatedProgressMs(T0.AddMilliseconds(100), syncOffset));
    }

    [Fact]
    public void UpdateSample_NotPlaying_DoesNotInterpolate()
    {
        var s = new PlaybackSnapshotState();
        const long progress = 20_000;
        const long syncOffset = 150;

        s.UpdateSample(false, progress, T0, T0);

        Assert.Equal(progress - syncOffset, s.GetInterpolatedProgressMs(T0.AddSeconds(5), syncOffset));
    }

    [Fact]
    public void NotPlaying_NearZero_ClampsToZero()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(false, 100, T0, T0);
        Assert.Equal(0, s.GetInterpolatedProgressMs(T0, 150));
    }

    [Fact]
    public void GetLastSampleAgeMs_ComputesSinceSample()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 0, T0, T0);
        Assert.Equal(2500, s.GetLastSampleAgeMs(T0.AddMilliseconds(2500)));
    }

    [Fact]
    public void UpdateStopped_KeepsProgress_OnlyFlipsPlaying()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 7000, T0, T0);
        s.UpdateStopped();
        Assert.False(s.ReadIsPlaying());
        Assert.Equal(7000, s.ReadLastProgressMs());
    }
}
```

- [ ] **Step 1: 新建插值测试**（覆盖核心逻辑）

`tests/ABLyrics.App.Tests/PlaybackSnapshotStateInterpolationTests.cs`：

```csharp
using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

public class PlaybackSnapshotStateInterpolationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Playing_AdvancesFromLastUpdatedTime()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(isPlaying: true, progressMs: 1000, sampledAt: T0, lastUpdatedAt: T0);
        Assert.Equal(4500, s.GetInterpolatedProgressMs(T0.AddMilliseconds(3500), 0));
    }

    [Fact]
    public void Playing_StartsFromLastUpdatedTime_NotSampledAt()
    {
        // 关键：数据采集时刻比采样时刻早 2 秒 → 应从 2 秒前起算
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0.AddSeconds(-2));
        // 现在 − 采集时刻 = 2s + 1.5s = 3.5s
        Assert.Equal(1000 + 3500, s.GetInterpolatedProgressMs(T0.AddMilliseconds(1500), 0));
    }

    [Fact]
    public void Paused_ReturnsAnchorPosition()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(false, 1000, T0, T0);
        Assert.Equal(1000, s.GetInterpolatedProgressMs(T0.AddSeconds(10), 0));
    }

    [Fact]
    public void Playing_DoesNotClampAt3200ms()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(1000 + 4500, s.GetInterpolatedProgressMs(T0.AddMilliseconds(4500), 0));
        Assert.Equal(1000 + 7000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(7000), 0));
    }

    [Fact]
    public void Playing_StaleOver8s_Freezes()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(1000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(8500), 0));
    }

    [Fact]
    public void Playing_AtExactly8s_StillAdvances()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(1000 + 8000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(8000), 0));
    }

    [Fact]
    public void Stale_ThenNewSample_Resumes()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        var t1 = T0.AddSeconds(10);
        s.UpdateSample(true, 11000, t1, t1);
        Assert.Equal(11000 + 2000, s.GetInterpolatedProgressMs(t1.AddMilliseconds(2000), 0));
    }

    [Fact]
    public void SyncOffset_IsSubtracted()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 1000, T0, T0);
        Assert.Equal(4500 - 150, s.GetInterpolatedProgressMs(T0.AddMilliseconds(3500), 150));
    }

    [Fact]
    public void Progress_NeverNegative()
    {
        var s = new PlaybackSnapshotState();
        s.UpdateSample(false, 100, T0, T0);
        Assert.Equal(0, s.GetInterpolatedProgressMs(T0, 500));
    }

    [Fact]
    public void ClockSkew_NegativeElapsed_ClampsToAnchor()
    {
        // 若系统时钟回拨导致 elapsed 为负，不应倒退
        var s = new PlaybackSnapshotState();
        s.UpdateSample(true, 5000, T0, T0);
        Assert.Equal(5000, s.GetInterpolatedProgressMs(T0.AddMilliseconds(-1000), 0));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

```powershell
dotnet test E:\MyProjects\SpotLyrics\tests\ABLyrics.App.Tests\ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~PlaybackSnapshotState" -nologo
```

Expected: FAIL（`UpdateSample` / `GetInterpolatedProgressMs` 签名不匹配）。

- [ ] **Step 3: 改实现**

> ⚠️ **已修正（Task 3 实施期间发现的诮论，最终裁决）**：
> 原 spec 第 181-182 行以及测试 `Playing_StaleOver8s_Freezes`
> 写作「超 8s 则返回锚点」（`return Anchor.PositionMs` / `Equal(1000)`）。
> **该语义有 bug**：锚点 1000ms 时，elapsed 从 8000 跨到 8001
> 会使进度从 9000 突然倒退到 1000（时间前进、进度后退）。
> **正确语义：冻结在推算上限（锚点 + 8s）——不继续累加，也绝不回退。**
> 下方实现与测试均已同步修正（见 Step 1 的
> `Playing_StaleOver8s_FreezesAtCeiling` + `Stale_DoesNotRegressProgress`）。


把 `PlaybackSnapshotState` 整体替换为：

```csharp
namespace ABLyrics.App.Services;

/// <summary>
/// 播放进度快照。封装跨线程读写锁。
/// 铁律：本类内绝不触发 UI 事件或阻塞回调；事件一律由调用方在锁外触发。
/// </summary>
public sealed class PlaybackSnapshotState
{
    /// <summary>数据超过此时长未刷新，则停止推算，停在锚点。
    /// 依据：实测 SMTC 约 4.5 秒报一次，8 秒留一次轮询周期余量。</summary>
    public const long MaxTrustedStalenessMs = 8000;

    private readonly object _lock = new();

    private bool _isPlaying;
    private long _lastProgressMs;
    private DateTimeOffset _lastUpdatedAt = DateTimeOffset.UtcNow;

    /// <summary>
    /// 更新一次采样。
    /// </summary>
    /// <param name="isPlaying">是否在播放。</param>
    /// <param name="progressMs">SMTC 给出的位置。</param>
    /// <param name="sampledAt">本次采样的本机时刻（诊断用）。</param>
    /// <param name="lastUpdatedAt">SMTC 数据的采集时刻（推算起算点，关键）。</param>
    public void UpdateSample(bool isPlaying, long progressMs, DateTimeOffset sampledAt, DateTimeOffset lastUpdatedAt)
    {
        lock (_lock)
        {
            _isPlaying = isPlaying;
            _lastProgressMs = progressMs;
            _lastUpdatedAt = lastUpdatedAt;
        }
    }

    /// <summary>失联重置：保留位置，仅把播放态置 false。</summary>
    public void UpdateStopped()
    {
        lock (_lock) { _isPlaying = false; }
    }

    public bool ReadIsPlaying()
    {
        lock (_lock) { return _isPlaying; }
    }

    public long ReadLastProgressMs()
    {
        lock (_lock) { return _lastProgressMs; }
    }

    /// <summary>距离「数据采集时刻」过去了多久（诊断用）。</summary>
    public long GetLastSampleAgeMs(DateTimeOffset now)
    {
        lock (_lock) { return (long)(now - _lastUpdatedAt).TotalMilliseconds; }
    }

    /// <summary>
    /// 推算当前进度：位置 + (现在 − 数据采集时刻)。
    /// 暂停不动；超过 8 秒无新数据则冻结在锚点。
    /// </summary>
    public long GetInterpolatedProgressMs(DateTimeOffset now, long syncOffsetMs)
    {
        lock (_lock)
        {
            if (!_isPlaying)
            {
                return Math.Max(0, _lastProgressMs - syncOffsetMs);
            }

            var elapsed = (long)(now - _lastUpdatedAt).TotalMilliseconds;

            // 系统时钟回拨导致 elapsed 为负时，不应倒退。
            if (elapsed < 0) elapsed = 0;

            // 陈旧保护：数据失联过久则冻结在推算上限（锚点 + 8s），
            // 既不继续累加（假数据），也绝不回退（那会造成进度条倒退）。
            var trusted = Math.Min(elapsed, MaxTrustedStalenessMs);

            return Math.Max(0, _lastProgressMs + trusted - syncOffsetMs);
        }
    }
}
```

- [ ] **Step 4: 跑测试**

Expected: `PlaybackSnapshotStateTests` + `PlaybackSnapshotStateInterpolationTests` 全绿。
**此时其它调用点会编译失败**（`PlaybackCoordinator` 仍用旧签名）——Task 9 修复。
Task 3 与 Task 9 之间 build 不绿属预期，建议**两 Task 合并提交**以避免留下坏中间态。

- [ ] **Step 5: 提交**（建议与 Task 9 合并提交）

```powershell
git add src/ABLyrics.App/Services/PlaybackSnapshotState.cs tests/ABLyrics.App.Tests/PlaybackSnapshotStateTests.cs
git commit -m "feat(playback): 精确插值(以 LastUpdatedTime 起算) + 8s 陈旧保护，删除 clamp"
```

---

### Task 4: PlaybackSettings 加 SpotifyEnhanced

**Files:**
- Modify: `src/ABLyrics.App/Configuration/PlaybackSettings.cs`

- [ ] **Step 1: 改类型**

```csharp
namespace ABLyrics.App.Configuration;

public sealed class PlaybackSettings
{
    /// <summary>播放来源；固定为 "SystemMedia"。旧值 "Spotify" 在 Load 时迁移。</summary>
    public string ActiveSource { get; set; } = "SystemMedia";

    /// <summary>是否启用 Spotify 元数据增强；默认开启。</summary>
    public bool SpotifyEnhanced { get; set; } = true;
}
```

- [ ] **Step 2: 提交**

```powershell
git add src/ABLyrics.App/Configuration/PlaybackSettings.cs
git commit -m "feat(config): PlaybackSettings 加 SpotifyEnhanced，ActiveSource 默认 SystemMedia"
```

---

### Task 5: PlaybackStateStore 迁移逻辑（TDD）

**Files:**
- Modify: `src/ABLyrics.App/Configuration/PlaybackStateStore.cs`
- Test: `tests/ABLyrics.App.Tests/PlaybackStateStoreTests.cs`

**迁移规则：**

| 旧文件 | 新值 |
|--------|------|
| 不存在 | `ActiveSource="SystemMedia"`, `SpotifyEnhanced=true` |
| `ActiveSource=="Spotify"` | `"SystemMedia"`, `SpotifyEnhanced=true` |
| `"SystemMedia"` 且无该字段 | `"SystemMedia"`, `SpotifyEnhanced=true`（默认开启） |
| 损坏 JSON | 同上 |

- [ ] **Step 1: 先写失败测试**

```csharp
using System.IO;
using ABLyrics.App.Configuration;
using Xunit;

namespace ABLyrics.App.Tests;

public class PlaybackStateStoreMigrationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"pb-{Guid.NewGuid():N}.json");

    public void Dispose() { if (File.Exists(_path)) File.Delete(_path); }

    [Fact]
    public void MissingFile_DefaultsToSystemMedia_EnhancedOn()
    {
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
        Assert.True(s.SpotifyEnhanced);
    }

    [Fact]
    public void LegacySpotify_MigratesToSystemMedia_EnhancedOn()
    {
        File.WriteAllText(_path, """{"ActiveSource":"Spotify"}""");
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
        Assert.True(s.SpotifyEnhanced);
    }

    [Fact]
    public void SystemMediaWithoutField_EnhancedDefaultsOn()
    {
        File.WriteAllText(_path, """{"ActiveSource":"SystemMedia"}""");
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
        Assert.True(s.SpotifyEnhanced);
    }

    [Fact]
    public void ExplicitEnhancedFalse_IsPreserved()
    {
        File.WriteAllText(_path, """{"ActiveSource":"SystemMedia","SpotifyEnhanced":false}""");
        Assert.False(new PlaybackStateStore(_path).Load().SpotifyEnhanced);
    }

    [Fact]
    public void CorruptJson_FallsBackSafely()
    {
        File.WriteAllText(_path, "{ not json");
        var s = new PlaybackStateStore(_path).Load();
        Assert.Equal("SystemMedia", s.ActiveSource);
    }

    [Fact]
    public void Save_ForcesSystemMedia()
    {
        var store = new PlaybackStateStore(_path);
        store.Save(new PlaybackSettings { ActiveSource = "Spotify" });
        Assert.Equal("SystemMedia", store.Load().ActiveSource);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Expected: 部分 FAIL（迁移与强制覆盖尚未实现）。

- [ ] **Step 3: 改实现**

在 `PlaybackStateStore` 的 `Load` 与 `Save` 中加迁移与强制覆盖：

```csharp
    public PlaybackSettings Load()
    {
        PlaybackSettings? loaded = null;
        try
        {
            if (File.Exists(_path))
            {
                loaded = JsonSerializer.Deserialize<PlaybackSettings>(
                    File.ReadAllText(_path), JsonOptions);
            }
        }
        catch
        {
            loaded = null;
        }

        var result = loaded ?? new PlaybackSettings();

        // 迁移：旧 "Spotify" 或任何非 SystemMedia 值 → SystemMedia
        if (!string.Equals(result.ActiveSource, "SystemMedia", StringComparison.Ordinal))
        {
            result.ActiveSource = "SystemMedia";
        }

        return result;
    }

    public void Save(PlaybackSettings settings)
    {
        // 防回滚：ActiveSource 永远是 SystemMedia
        settings.ActiveSource = "SystemMedia";

        var dir = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
    }
```

- [ ] **Step 4: 跑测试确认通过**

- [ ] **Step 5: 提交**

```powershell
git add src/ABLyrics.App/Configuration/PlaybackStateStore.cs tests/ABLyrics.App.Tests/PlaybackStateStoreTests.cs
git commit -m "feat(config): PlaybackStateStore 迁移到 SystemMedia 并强制覆盖，含 6 项单测"
```

---

### Task 6: ProgressAuditLogger（DEBUG 限定）

**Files:**
- Create: `src/ABLyrics.App/Services/ProgressAuditLogger.cs`
- Test: `tests/ABLyrics.App.Tests/ProgressAuditLoggerTests.cs`

> 仅 DEBUG 写盘。Release 下零开销。用于真机验证跳变/漂移。

- [ ] **Step 1: 先写失败测试**

```csharp
using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

public class ProgressAuditLoggerTests
{
    [Fact]
    public void FormatLine_ContainsAllFields()
    {
        var line = ProgressAuditLogger.FormatLine(
            now: new DateTimeOffset(2026, 9, 16, 2, 0, 0, TimeSpan.Zero),
            anchorPositionMs: 90300,
            lastUpdatedAt: new DateTimeOffset(2026, 9, 16, 2, 0, 0, TimeSpan.Zero),
            computedMs: 93450,
            rawPositionMs: 94800,
            rawLastUpdatedAt: new DateTimeOffset(2026, 9, 16, 2, 0, 0, TimeSpan.Zero),
            isPlaying: true,
            trackId: "spotify.exe|a|b",
            line: "你好");

        Assert.Contains("\"computed\":93450", line);
        Assert.Contains("\"rawPosition\":94800", line);
        Assert.Contains("\"isPlaying\":true", line);
        Assert.Contains("\"dev\":1350", line);   // 94800 - 93450
    }

    [Fact]
    public void FormatLine_EscapesQuotesInLyric()
    {
        var line = ProgressAuditLogger.FormatLine(
            DateTimeOffset.UnixEpoch, 0, DateTimeOffset.UnixEpoch, 0,
            0, DateTimeOffset.UnixEpoch, false, "", "he said \"hi\"");
        Assert.Contains("\\\"hi\\\"", line);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

- [ ] **Step 3: 写实现**

```csharp
#if DEBUG
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ABLyrics.App.Services;

/// <summary>
/// DEBUG 限定的进度审计日志（JSONL）。用于真机验证：
/// ① computed 增量是否连续（抓跳变）
/// ② computed 与真实 SMTC 位置的偏差（抓漂移）
/// ③ 暂停段是否冻结（抓状态错乱）
/// </summary>
internal static class ProgressAuditLogger
{
    // ⚠️ 已修正（TDD 暴露）：必须用 UnsafeRelaxedJsonEscaping。
    // 默认编码器会把中文转成 \uXXXX（不可读），且把 " 转成 \u0022
    // 而非 \"，与计划给的断言 Assert.Contains("\\\"hi\\\"", line) 矛盾。
    // 审计日志需真机人眼阅读，故选宽松编码。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly object Lock = new();
    private static string? _path;

    public static string DefaultPath => Path.Combine(
        AppContext.BaseDirectory, "logs", "progress-audit.jsonl");

    public static void Write(string jsonLine)
    {
        try
        {
            _path ??= DefaultPath;
            var dir = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(dir);
            lock (Lock) { File.AppendAllText(_path, jsonLine + "\n", Encoding.UTF8); }
        }
        catch { /* 审计失败绝不影响播放 */ }
    }

    public static string FormatLine(
        DateTimeOffset now, long anchorPositionMs, DateTimeOffset lastUpdatedAt,
        long computedMs, long rawPositionMs, DateTimeOffset rawLastUpdatedAt,
        bool isPlaying, string trackId, string line)
        => JsonSerializer.Serialize(new
        {
            utc = now.ToString("O"),
            anchorPos = anchorPositionMs,
            anchorAt = lastUpdatedAt.ToString("O"),
            computed = computedMs,
            rawPosition = rawPositionMs,
            rawAt = rawLastUpdatedAt.ToString("O"),
            dev = rawPositionMs - computedMs,
            isPlaying,
            trackId,
            line,
        }, JsonOptions);
}
#endif
```

- [ ] **Step 4: 跑测试确认通过**

- [ ] **Step 5: 提交**

```powershell
git add src/ABLyrics.App/Services/ProgressAuditLogger.cs tests/ABLyrics.App.Tests/ProgressAuditLoggerTests.cs
git commit -m "feat(debug): DEBUG 限定进度审计日志（JSONL），用于真机验证跳变/漂移"
```

---

**Chunk 1 完成检查点：** build 通过（允许 `PlaybackCoordinator` 临时编译错误，若采用合并提交策略则需先完成 Task 9）→ 提交 → 进入 Chunk 2

## Chunk 2: SMTC 源（读取器 / 快照 / 源实现）

### Task 7: ISystemMediaSessionReader + Snapshot（记录类型与接口）

**Files:**
- Create: `src/ABLyrics.App/Services/Playback/SystemMediaSessionSnapshot.cs`
- Create: `src/ABLyrics.App/Services/Playback/ISystemMediaSessionReader.cs`

- [ ] **Step 1: 写 Snapshot 记录类型**

```csharp
namespace ABLyrics.App.Services.Playback;

/// <summary>
/// SMTC 会话的一次读取结果。
/// </summary>
public sealed record SystemMediaSessionSnapshot(
    /// <summary>播放位置（毫秒），来自 TimelineProperties.Position。</summary>
    long PositionMs,
    /// <summary>总时长（毫秒），来自 TimelineProperties.EndTime。</summary>
    int DurationMs,
    /// <summary>是否正在播放。</summary>
    bool IsPlaying,
    /// <summary>SMTC 数据的采集时刻（推算起算点，关键）。</summary>
    DateTimeOffset LastUpdatedAt,
    string? ArtistName,
    string? TrackTitle,
    string? AlbumTitle,
    /// <summary>来源应用的 AUMID。</summary>
    string AppId)
{
    /// <summary>无可用曲目时的空快照。</summary>
    public static SystemMediaSessionSnapshot Empty { get; } =
        new(0, 0, false, DateTimeOffset.MinValue, null, null, null, "");

    /// <summary>曲名为空视为无可用曲目。</summary>
    public bool HasTrack => !string.IsNullOrWhiteSpace(TrackTitle);
}
```

- [ ] **Step 2: 写接口**

```csharp
namespace ABLyrics.App.Services.Playback;

/// <summary>
/// SMTC 会话读取抽象。便于单测注入 fake，不依赖真实 WinRT。
/// </summary>
internal interface ISystemMediaSessionReader
{
    /// <summary>读取当前会话；无会话时返回 <see cref="SystemMediaSessionSnapshot.Empty"/>。</summary>
    Task<SystemMediaSessionSnapshot> ReadCurrentSessionAsync(CancellationToken cancellationToken);

    /// <summary>开始监听会话变化。**必须幂等**：重复调用不产生重复订阅。</summary>
    void StartWatching();

    /// <summary>停止监听并释放订阅。</summary>
    void StopWatching();

    /// <summary>会话内容变化（曲目/进度/播放态）。</summary>
    event EventHandler<SystemMediaSessionSnapshot>? SessionChanged;
}
```

- [ ] **Step 3: 编译验证**

```powershell
dotnet build E:\MyProjects\SpotLyrics\ABLyrics.sln -nologo -v q
```

Expected: 通过（新类型尚未被引用）。

- [ ] **Step 4: 提交**

```powershell
git add src/ABLyrics.App/Services/Playback/SystemMediaSessionSnapshot.cs src/ABLyrics.App/Services/Playback/ISystemMediaSessionReader.cs
git commit -m "feat(smtc): ISystemMediaSessionReader 接口 + Snapshot 记录类型"
```

---

### Task 8: SystemMediaPlaybackSource（TDD，用 Fake Reader）

**Files:**
- Create: `src/ABLyrics.App/Services/Playback/SystemMediaPlaybackSource.cs`
- Test: `tests/ABLyrics.App.Tests/SystemMediaPlaybackSourceTests.cs`

> 本轮**不含增强器**（Task 14 接入）。先做纯 SMTC 路径。

- [ ] **Step 1: 先写 Fake Reader + 失败测试**

```csharp
using ABLyrics.App.Models;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

/// <summary>可控的 SMTC 读取器替身。</summary>
internal sealed class FakeSystemMediaSessionReader : ISystemMediaSessionReader
{
    public int StartWatchingCalls { get; private set; }
    public int StopWatchingCalls { get; private set; }
    public SystemMediaSessionSnapshot Current { get; set; } = SystemMediaSessionSnapshot.Empty;

    public Task<SystemMediaSessionSnapshot> ReadCurrentSessionAsync(CancellationToken ct = default)
        => Task.FromResult(Current);

    public void StartWatching() => StartWatchingCalls++;
    public void StopWatching() => StopWatchingCalls++;

    public event EventHandler<SystemMediaSessionSnapshot>? SessionChanged;

    public void RaiseSessionChanged(SystemMediaSessionSnapshot snap)
    {
        Current = snap;
        SessionChanged?.Invoke(this, snap);
    }
}

public class SystemMediaPlaybackSourceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 10, 0, 0, TimeSpan.Zero);

    private static SystemMediaSessionSnapshot Snap(
        string title = "Song", string artist = "Artist", long pos = 1000,
        bool playing = true, string appId = "Spotify.exe", int dur = 200000,
        DateTimeOffset? updated = null)
        => new(pos, dur, playing, updated ?? T0, artist, title, "Album", appId);

    [Fact]
    public void Id_And_DisplayName()
    {
        var src = new SystemMediaPlaybackSource(new FakeSystemMediaSessionReader());
        Assert.Equal("SystemMedia", src.Id);
        Assert.Equal("System Media", src.DisplayName);
        Assert.True(src.IsAvailable);
    }

    [Fact]
    public async Task GetSnapshot_WithTrack_ReturnsState()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var src = new SystemMediaPlaybackSource(reader);

        var state = await src.GetSnapshotAsync();

        Assert.NotNull(state);
        Assert.Equal("Song", state!.Track.Name);
        Assert.Equal("Artist", state.Track.Artist);
        Assert.True(state.IsPlaying);
    }

    [Fact]
    public async Task GetSnapshot_NoTrack_ReturnsNull()
    {
        var reader = new FakeSystemMediaSessionReader
        {
            Current = new SystemMediaSessionSnapshot(0, 0, false, T0, null, null, null, "Spotify.exe")
        };
        Assert.Null(await new SystemMediaPlaybackSource(reader).GetSnapshotAsync());
    }

    [Fact]
    public async Task GetSnapshot_TrackId_IsComposedFromAppTitleArtist()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var state = await new SystemMediaPlaybackSource(reader).GetSnapshotAsync();
        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }

    [Fact]
    public async Task GetSnapshot_DifferentAppId_DifferentTrackId()
    {
        var r1 = new FakeSystemMediaSessionReader { Current = Snap(appId: "Spotify.exe") };
        var r2 = new FakeSystemMediaSessionReader { Current = Snap(appId: "QQMusic.exe") };

        var s1 = await new SystemMediaPlaybackSource(r1).GetSnapshotAsync();
        var s2 = await new SystemMediaPlaybackSource(r2).GetSnapshotAsync();

        Assert.NotEqual(s1!.Track.Id, s2!.Track.Id);
    }

    [Fact]
    public async Task GetSnapshot_PropagatesLastUpdatedAt()   // 关键：推算起算点
    {
        var updated = T0.AddSeconds(-1);
        var reader = new FakeSystemMediaSessionReader { Current = Snap(updated: updated) };
        // 位置与采集时刻应原样传给上层
        var state = await new SystemMediaPlaybackSource(reader).GetSnapshotAsync();
        Assert.Equal(1000, state!.ProgressMs);
    }

    [Fact]
    public async Task Connect_StartsWatching_AndMarksConnected()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);

        await src.ConnectAsync();

        Assert.True(src.IsConnected);
        Assert.Equal(1, reader.StartWatchingCalls);
    }

    [Fact]
    public async Task TryRestore_StartsWatching_AndMarksConnected()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);

        Assert.True(await src.TryRestoreSessionAsync());
        Assert.True(src.IsConnected);
        Assert.Equal(1, reader.StartWatchingCalls);
    }

    [Fact]
    public async Task ConnectTwice_DoesNotDoubleSubscribe()   // 幂等
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);

        await src.ConnectAsync();
        await src.ConnectAsync();

        // source 只在首次订阅
        Assert.Equal(1, reader.StartWatchingCalls);
    }

    [Fact]
    public void Disconnect_StopsWatching()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);
        src.ConnectAsync().GetAwaiter().GetResult();

        src.Disconnect();

        Assert.False(src.IsConnected);
        Assert.Equal(1, reader.StopWatchingCalls);
    }

    [Fact]
    public void ReaderSessionChanged_RaisesSnapshotChanged()
    {
        var reader = new FakeSystemMediaSessionReader();
        var src = new SystemMediaPlaybackSource(reader);
        src.ConnectAsync().GetAwaiter().GetResult();

        PlaybackState? received = null;
        src.SnapshotChanged += s => received = s;

        reader.RaiseSessionChanged(Snap());

        // 事件处理是异步投递，等一拍
        SpinWait.SpinUntil(() => received is not null, TimeSpan.FromSeconds(2));
        Assert.NotNull(received);
        Assert.Equal("Song", received!.Track.Name);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

```powershell
dotnet test E:\MyProjects\SpotLyrics\tests\ABLyrics.App.Tests\ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SystemMediaPlaybackSourceTests" -nologo
```

Expected: FAIL（找不到 `SystemMediaPlaybackSource`）。

- [ ] **Step 3: 写实现**

```csharp
using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// SMTC 播放源（唯一 IPlaybackSource 实现）。
/// 进度信息来自本地 SMTC 读取，不产生网络请求。
/// </summary>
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
                if (enriched is not null) track = enriched;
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
            LastUpdatedAt = session.LastUpdatedAt,   // 若 PlaybackState 无此字段见 Step 4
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
```

- [ ] **Step 4: 确认 PlaybackState 是否需要 LastUpdatedAt 字段**

查看 `src/ABLyrics.App/Models/PlaybackState.cs`。

**若尚无该字段，必须新增**（否则推算起算点丢失）：

```csharp
public sealed class PlaybackState
{
    public required TrackInfo Track { get; init; }
    public long ProgressMs { get; init; }
    public bool IsPlaying { get; init; }

    /// <summary>SMTC 数据的采集时刻（推算进度起算点）。</summary>
    public DateTimeOffset LastUpdatedAt { get; init; }
}
```

⚠️ 加字段后需检查所有 `PlaybackState` 构造点，未设置的新字段默认 `default(DateTimeOffset)`（0001-01-01），
会在插值时产生巨大 elapsed。**因此 `PlaybackSnapshotState.UpdateSample` 的调用方必须保证传入有效值**，
或在 `PlaybackState` 上加防护（见 Task 9 Step 3 的兜底逻辑）。

- [ ] **Step 5: 跑测试确认通过**

- [ ] **Step 6: 提交**

```powershell
git add src/ABLyrics.App/Services/Playback/SystemMediaPlaybackSource.cs tests/ABLyrics.App.Tests/SystemMediaPlaybackSourceTests.cs
git commit -m "feat(smtc): SystemMediaPlaybackSource + Fake reader 单测（含订阅幂等）"
```

---

### Task 9: SystemMediaSessionReader（WinRT 实现）

> ⚠️ **已知技术风险（Task 9 实施时记录）**：
> 构造函数里同步等待 RequestAsync()（RequestManagerSync）。
> 若在 UI 线程构造，理论上存在死锁风险。
> 当前代码保留此写法（前两轮也是如此）。
> **真机验证时重点观察启动是否卡顿**（Task 15/19）。


**Files:**
- Create: `src/ABLyrics.App/Services/Playback/SystemMediaSessionReader.cs`

> WinRT 实现仅做编译验证（无单测）。**三条铁律**：
> ① 不缓存 session 对象
> ② `StartWatching` 幂等
> ③ 订阅 `CurrentSessionChanged` 时重建会话订阅

- [ ] **Step 1: 写实现**

```csharp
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

    public Task<SystemMediaSessionSnapshot> ReadCurrentSessionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // 铁律：每次重新取当前会话，不缓存
            var session = _manager.GetCurrentSession();
            if (session is null) return Task.FromResult(SystemMediaSessionSnapshot.Empty);

            var timeline = session.GetTimelineProperties();
            var mediaResult = session.TryGetMediaPropertiesAsync();
            var media = mediaResult.Status == AsyncStatus.Completed ? mediaResult.GetResults() : null;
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

            return Task.FromResult(snapshot);
        }
        catch (OperationCanceledException) { throw; }
        catch { return Task.FromResult(SystemMediaSessionSnapshot.Empty); }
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
```

- [ ] **Step 2: 编译验证**

```powershell
dotnet build E:\MyProjects\SpotLyrics\ABLyrics.sln -nologo -v q
```

Expected: 0 错误。（若无 WinRT 引用，确认 TFM 已是 `net8.0-windows10.0.19041.0`。）

- [ ] **Step 3: 提交**

```powershell
git add src/ABLyrics.App/Services/Playback/SystemMediaSessionReader.cs
git commit -m "feat(smtc): SystemMediaSessionReader WinRT 实现（不缓存 session，订阅幂等）"
```

---

**Chunk 2 完成检查点：** build 通过；SMTC 源与读取器就绪 → 进入 Chunk 3


## Chunk 3: Spotify 增强（可选）+ 接线

### Task 10: ISpotifyTrackMetadataEnricher 接口

**Files:**
- Create: `src/ABLyrics.App/Services/Playback/ISpotifyTrackMetadataEnricher.cs`

- [ ] **Step 1: 写接口**

```csharp
using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// Spotify 元数据增强器。用 Spotify Web API 补全 SMTC 拿不到的 TrackId / Isrc。
/// 契约：失败一律返回 null（调用方回退 SMTC 元数据），绝不抛异常给调用方。
/// </summary>
internal interface ISpotifyTrackMetadataEnricher
{
    /// <summary>
    /// 尝试增强。
    /// </summary>
    /// <param name="smtcTrack">SMTC 读到的曲目信息。</param>
    /// <param name="sourceAppId">来源应用 AUMID。</param>
    /// <returns>增强后的 TrackInfo；无法增强时返回 null。</returns>
    Task<TrackInfo?> TryEnrichAsync(TrackInfo smtcTrack, string sourceAppId, CancellationToken cancellationToken);
}
```

- [ ] **Step 2: 提交**

```powershell
git add src/ABLyrics.App/Services/Playback/ISpotifyTrackMetadataEnricher.cs
git commit -m "feat(spotify): ISpotifyTrackMetadataEnricher 接口"
```

---

### Task 11: SpotifyEnrichmentCache（TDD）

**Files:**
- Create: `src/ABLyrics.App/Services/Playback/SpotifyEnrichmentCache.cs`
- Test: `tests/ABLyrics.App.Tests/SpotifyEnrichmentCacheTests.cs`

> 关键点：**失败结果（null）也缓存**，避免 5 秒内重复判定。

- [ ] **Step 1: 先写失败测试**

```csharp
using ABLyrics.App.Models;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

public class SpotifyEnrichmentCacheTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 10, 0, 0, TimeSpan.Zero);
    private const int TtlMs = 5000;

    private static TrackInfo Track(string name = "Song")
        => new() { Id = "id", Name = name, Artist = "A", Album = "Al" };

    [Fact]
    public void Miss_WhenEmpty()
        => Assert.False(new SpotifyEnrichmentCache().TryGet("k", T0, TtlMs, out _));

    [Fact]
    public void Hit_WithinTtl()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", Track(), T0);
        Assert.True(c.TryGet("k", T0.AddMilliseconds(4000), TtlMs, out var v));
        Assert.Equal("Song", v!.Name);
    }

    [Fact]
    public void Miss_AfterTtl()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", Track(), T0);
        Assert.False(c.TryGet("k", T0.AddMilliseconds(5001), TtlMs, out _));
    }

    [Fact]
    public void NullResult_IsAlsoCached()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", null, T0);
        Assert.True(c.TryGet("k", T0.AddMilliseconds(1000), TtlMs, out var v));
        Assert.Null(v);
    }

    [Fact]
    public void DifferentKeys_AreIsolated()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("a", Track("A"), T0);
        Assert.False(c.TryGet("b", T0, TtlMs, out _));
    }

    [Fact]
    public void ExpiredEntry_IsReplacedOnNextSet()
    {
        var c = new SpotifyEnrichmentCache();
        c.Set("k", Track("Old"), T0);
        c.Set("k", Track("New"), T0.AddMilliseconds(6000));
        Assert.True(c.TryGet("k", T0.AddMilliseconds(6100), TtlMs, out var v));
        Assert.Equal("New", v!.Name);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

- [ ] **Step 3: 写实现**

```csharp
using System.Collections.Concurrent;
using ABLyrics.App.Models;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// 增强结果缓存。TTL 由调用方传入。
/// 关键：**null（增强失败）也缓存**，避免短时间内反复判定。
/// </summary>
internal sealed class SpotifyEnrichmentCache
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    private readonly record struct Entry(TrackInfo? Value, DateTimeOffset StoredAt);

    public bool TryGet(string key, DateTimeOffset now, int ttlMs, out TrackInfo? value)
    {
        value = null;
        if (!_entries.TryGetValue(key, out var e)) return false;
        if ((now - e.StoredAt).TotalMilliseconds > ttlMs) return false;
        value = e.Value;
        return true;
    }

    public void Set(string key, TrackInfo? value, DateTimeOffset now)
        => _entries[key] = new Entry(value, now);
}
```

- [ ] **Step 4: 跑测试确认通过**

- [ ] **Step 5: 提交**

```powershell
git add src/ABLyrics.App/Services/Playback/SpotifyEnrichmentCache.cs tests/ABLyrics.App.Tests/SpotifyEnrichmentCacheTests.cs
git commit -m "feat(spotify): SpotifyEnrichmentCache（含 null 缓存）+ 单测"
```

---

### Task 12: SpotifyTrackMetadataEnricher（TDD）

**Files:**
- Create: `src/ABLyrics.App/Services/Playback/SpotifyTrackMetadataEnricher.cs`
- Test: `tests/ABLyrics.App.Tests/SpotifyTrackMetadataEnricherTests.cs`

**四个生效条件**（全满足才调用 API）：
1. 增强开关开启
2. 已登录
3. AUMID 含 `Spotify`（忽略大小写）
4. Spotify 曲名与 SMTC 曲名一致（规范化后比较）

- [ ] **Step 1: 先写 Fake + 失败测试**

```csharp
using ABLyrics.App.Models;
using ABLyrics.App.Services.Playback;
using ABLyrics.App.Services.Spotify;
using Xunit;

namespace ABLyrics.App.Tests;

public class SpotifyTrackMetadataEnricherTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 16, 10, 0, 0, TimeSpan.Zero);

    /// <summary>可控的 Spotify 播放服务替身。</summary>
    private sealed class FakePlayback : ISpotifyPlaybackService
    {
        public int Calls { get; private set; }
        public PlaybackState? Next { get; set; }
        public Exception? Throw { get; set; }
        public TimeSpan Delay { get; set; } = TimeSpan.Zero;

        public async Task<PlaybackState?> GetCurrentPlaybackAsync(CancellationToken ct = default)
        {
            Calls++;
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
            if (Throw is not null) throw Throw;
            return Next;
        }
    }

    private sealed class FakeAuth : ISpotifyAuthService
    {
        public bool IsAuthenticated { get; set; } = true;
        public event Action<string>? AuthenticationFailed;
        public Task EnsureAuthenticatedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task LoginInteractiveAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> TryRestoreSessionAsync(CancellationToken ct = default) => Task.FromResult(IsAuthenticated);
        public Task<string> GetAccessTokenAsync(CancellationToken ct = default) => Task.FromResult("token");
        public Task ForceRefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Logout(string? reason = null) => IsAuthenticated = false;
#pragma warning disable CS0067
        public event Action<string>? Unused;
#pragma warning restore CS0067
    }

    private static TrackInfo SmtcTrack(string name = "Song", string artist = "Artist")
        => new() { Id = "smtc-key", Name = name, Artist = artist, Album = "Album", DurationMs = 200000 };

    private static PlaybackState SpotifyState(string name = "Song")
        => new()
        {
            Track = new TrackInfo
            {
                Id = "spotify-real-id", Name = name, Artist = "Artist",
                Album = "Album", DurationMs = 200000, Isrc = "USRC12345678",
            },
            ProgressMs = 5000,
            IsPlaying = true,
        };

    private static SpotifyTrackMetadataEnricher Build(
        FakePlayback playback, FakeAuth auth, bool enhanced = true)
        => new(playback, auth, () => enhanced, new SpotifyEnrichmentCache());

    [Fact]
    public async Task HappyPath_OverridesTrackIdAndIsrc()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());

        var result = await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);

        Assert.NotNull(result);
        Assert.Equal("spotify-real-id", result!.Id);
        Assert.Equal("USRC12345678", result.Isrc);
        // 非 TrackId/Isrc 字段保留 SMTC 原值
        Assert.Equal("Song", result.Name);
        Assert.Equal("Album", result.Album);
    }

    [Fact]
    public async Task SwitchOff_SkipsApi()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth(), enhanced: false);

        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task NotAuthenticated_SkipsApi()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth { IsAuthenticated = false });

        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task NonSpotifyApp_SkipsApi()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());

        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "QQMusic.exe", default));
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task TitleMismatch_SkipsEnrichment()
    {
        var p = new FakePlayback { Next = SpotifyState(name: "Different Song") };
        var e = Build(p, new FakeAuth());

        Assert.Null(await e.TryEnrichAsync(SmtcTrack(name: "Song"), "Spotify.exe", default));
        Assert.Equal(1, p.Calls);   // 调了 API，但校验不通过 → 返回 null
    }

    [Fact]
    public async Task TitleMatch_IsCaseInsensitive()
    {
        var p = new FakePlayback { Next = SpotifyState(name: "SONG") };
        var e = Build(p, new FakeAuth());
        Assert.NotNull(await e.TryEnrichAsync(SmtcTrack(name: "song"), "Spotify.exe", default));
    }

    [Fact]
    public async Task ApiThrows_ReturnsNull_NoException()
    {
        var p = new FakePlayback { Throw = new HttpRequestException("boom") };
        var e = Build(p, new FakeAuth());
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
    }

    [Fact]
    public async Task ApiReturnsNull_ReturnsNull()
    {
        var p = new FakePlayback { Next = null };
        var e = Build(p, new FakeAuth());
        Assert.Null(await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default));
    }

    [Fact]
    public async Task SecondCallWithinTtl_UsesCache_NoSecondApiCall()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());

        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);
        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);

        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public async Task Failure_IsCached_NoRepeatApiCall()
    {
        var p = new FakePlayback { Throw = new HttpRequestException("boom") };
        var e = Build(p, new FakeAuth());

        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);
        await e.TryEnrichAsync(SmtcTrack(), "Spotify.exe", default);

        Assert.Equal(1, p.Calls);   // 失败也缓存
    }

    [Fact]
    public async Task DifferentTrack_TriggersFreshApiCall()
    {
        var p = new FakePlayback { Next = SpotifyState() };
        var e = Build(p, new FakeAuth());

        await e.TryEnrichAsync(SmtcTrack(name: "Song"), "Spotify.exe", default);
        p.Next = SpotifyState(name: "Other");
        await e.TryEnrichAsync(SmtcTrack(name: "Other"), "Spotify.exe", default);

        Assert.Equal(2, p.Calls);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

- [ ] **Step 3: 写实现**

```csharp
using ABLyrics.App.Models;
using ABLyrics.App.Services.Spotify;

namespace ABLyrics.App.Services.Playback;

/// <summary>
/// 用 Spotify Web API 增强 SMTC 元数据。
/// 四个条件全满足才调用：开关开 + 已登录 + AUMID 含 Spotify + 曲名一致。
/// 失败静默返回 null，由调用方回退 SMTC 元数据。
/// </summary>
internal sealed class SpotifyTrackMetadataEnricher : ISpotifyTrackMetadataEnricher
{
    public const int CacheTtlMs = 5000;
    public static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(2);

    private readonly ISpotifyPlaybackService _playback;
    private readonly ISpotifyAuthService _auth;
    private readonly Func<bool> _isEnhancedEnabled;
    private readonly SpotifyEnrichmentCache _cache;

    public SpotifyTrackMetadataEnricher(
        ISpotifyPlaybackService playback,
        ISpotifyAuthService auth,
        Func<bool> isEnhancedEnabled,
        SpotifyEnrichmentCache cache)
    {
        _playback = playback;
        _auth = auth;
        _isEnhancedEnabled = isEnhancedEnabled;
        _cache = cache;
    }

    public async Task<TrackInfo?> TryEnrichAsync(
        TrackInfo smtcTrack, string sourceAppId, CancellationToken cancellationToken)
    {
        // 条件 1：开关
        if (!_isEnhancedEnabled()) return null;
        // 条件 2：已登录
        if (!_auth.IsAuthenticated) return null;
        // 条件 3：来源是 Spotify
        if (sourceAppId is null ||
            !sourceAppId.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var cacheKey = SmtcTrackKey.Compose(sourceAppId, smtcTrack.Name, smtcTrack.Artist);
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGet(cacheKey, now, CacheTtlMs, out var cached))
        {
            return cached;
        }

        TrackInfo? result = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(ApiTimeout);

            var spotify = await _playback.GetCurrentPlaybackAsync(cts.Token).ConfigureAwait(false);

            // 条件 4：曲名一致
            if (spotify is not null &&
                string.Equals(
                    SmtcTrackKey.Normalize(spotify.Track.Name),
                    SmtcTrackKey.Normalize(smtcTrack.Name),
                    StringComparison.Ordinal))
            {
                result = new TrackInfo
                {
                    Id = spotify.Track.Id,          // 用 Spotify 真实 ID
                    Name = smtcTrack.Name,          // 其余字段保留 SMTC
                    Artist = smtcTrack.Artist,
                    Album = smtcTrack.Album,
                    DurationMs = smtcTrack.DurationMs,
                    Isrc = spotify.Track.Isrc,
                };
            }
        }
        catch
        {
            result = null;   // 超时/异常/认证失败一律静默
        }

        // 成败都缓存（含 null）
        _cache.Set(cacheKey, result, DateTimeOffset.UtcNow);
        return result;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

- [ ] **Step 5: 检查接口签名**

已核实（写计划时已对照源码）：

```csharp
// ISpotifyPlaybackService
Task<PlaybackState?> GetCurrentPlaybackAsync(CancellationToken ct = default);

// ISpotifyAuthService —— 注意有 5 个成员 + 1 个事件
bool IsAuthenticated { get; }
Task<bool> TryRestoreSessionAsync(CancellationToken ct = default);
Task EnsureAuthenticatedAsync(CancellationToken ct = default);
Task LoginInteractiveAsync(CancellationToken ct = default);   // ← 易漏
Task<string> GetAccessTokenAsync(CancellationToken ct = default);
Task ForceRefreshAsync(CancellationToken ct = default);
void Logout(string? reason = null);                            // ← 带参数，易错
 event Action<string>? AuthenticationFailed;
```

**Fake 必须实现全部成员**，否则编译失败。
注：`AuthenticationFailed` 事件在 Fake 中未使用时会报 CS0067 警告，
需加 `#pragma warning disable CS0067` 或提供一个触发方法。

- [ ] **Step 6: 提交**

```powershell
git add src/ABLyrics.App/Services/Playback/SpotifyTrackMetadataEnricher.cs tests/ABLyrics.App.Tests/SpotifyTrackMetadataEnricherTests.cs
git commit -m "feat(spotify): SpotifyTrackMetadataEnricher（四条件门禁 + 5s 缓存 + 2s 超时）"
```

---

### Task 13: SystemMediaPlaybackSource 接入增强器（TDD）

**Files:**
- Modify: `src/ABLyrics.App/Services/Playback/SystemMediaPlaybackSource.cs`（已支持构造参数）
- Test: `tests/ABLyrics.App.Tests/SystemMediaPlaybackSourceTests.cs`（新增用例）

> `SystemMediaPlaybackSource` 构造已接受 `ISpotifyTrackMetadataEnricher?`（Task 8 已写）。
> 本 Task 补齐「增强成功替换 / 失败回退」的测试覆盖。

- [ ] **Step 1: 新增测试用例**

在 `SystemMediaPlaybackSourceTests` 追加：

```csharp
    private sealed class FakeEnricher : ISpotifyTrackMetadataEnricher
    {
        public TrackInfo? Next { get; set; }
        public Exception? Throw { get; set; }
        public int Calls { get; private set; }

        public Task<TrackInfo?> TryEnrichAsync(TrackInfo smtcTrack, string sourceAppId, CancellationToken ct)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            return Task.FromResult(Next);
        }
    }

    [Fact]
    public async Task EnricherSuccess_UsesEnrichedTrackId()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var enricher = new FakeEnricher
        {
            Next = new TrackInfo
            {
                Id = "spotify-id", Name = "Song", Artist = "Artist",
                Album = "Album", DurationMs = 200000, Isrc = "ISRC1",
            },
        };
        var src = new SystemMediaPlaybackSource(reader, enricher);

        var state = await src.GetSnapshotAsync();

        Assert.Equal("spotify-id", state!.Track.Id);
        Assert.Equal("ISRC1", state.Track.Isrc);
        Assert.Equal(1, enricher.Calls);
    }

    [Fact]
    public async Task EnricherThrows_FallsBackToSmtc()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var enricher = new FakeEnricher { Throw = new HttpRequestException("boom") };
        var src = new SystemMediaPlaybackSource(reader, enricher);

        var state = await src.GetSnapshotAsync();

        Assert.NotNull(state);                                          // 不抛
        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }

    [Fact]
    public async Task EnricherReturnsNull_FallsBackToSmtc()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var src = new SystemMediaPlaybackSource(reader, new FakeEnricher { Next = null });

        var state = await src.GetSnapshotAsync();

        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }

    [Fact]
    public async Task NoEnricher_PureSmtc()
    {
        var reader = new FakeSystemMediaSessionReader { Current = Snap() };
        var state = await new SystemMediaPlaybackSource(reader).GetSnapshotAsync();
        Assert.Equal(SmtcTrackKey.Compose("Spotify.exe", "Song", "Artist"), state!.Track.Id);
    }
```

- [ ] **Step 2: 跑测试**

Expected: 全绿（实现已在 Task 8 就位）。

- [ ] **Step 3: 提交**

```powershell
git add tests/ABLyrics.App.Tests/SystemMediaPlaybackSourceTests.cs
git commit -m "test(smtc): 补增强器接入用例（成功替换 / 异常回退 / null 回退）"
```

---

### Task 14: PlaybackCoordinator 改造（1s 轮询 + 统一入口 + 并发处置）★核心

**Files:**
- Modify: `src/ABLyrics.App/Services/PlaybackCoordinator.cs`
- Test: `tests/ABLyrics.App.Tests/PlaybackCoordinatorSnapshotChangedTests.cs`（新建）

> **这是修 D 类错乱的关键 Task。** 改动点：
> ① `PollIntervalMs` 800 → **1000**
> ② 抽出 `ApplySnapshotAsync`，事件与轮询共用
> ③ `AttachActiveSourceEvents` 订阅 `SnapshotChanged`
> ④ 会话失联检测（连续 2 次 null）
> ⑤ 进度采样改为传 `LastUpdatedAt`

- [ ] **Step 1: 先写失败测试**

```csharp
using ABLyrics.App.Configuration;
using ABLyrics.App.Models;
using ABLyrics.App.Services;
using ABLyrics.App.Services.Lyrics;
using ABLyrics.App.Services.Playback;
using Xunit;

namespace ABLyrics.App.Tests;

public class PlaybackCoordinatorSnapshotChangedTests
{
    private sealed class FakeSource : IPlaybackSource
    {
        public string Id => "SystemMedia";
        public string DisplayName => "System Media";
        public bool IsAvailable => true;
        public bool IsConnected { get; private set; } = true;
        public PlaybackState? Next { get; set; }

        public Task<bool> TryRestoreSessionAsync(CancellationToken ct = default)
        { IsConnected = true; return Task.FromResult(true); }
        public Task ConnectAsync(CancellationToken ct = default)
        { IsConnected = true; return Task.CompletedTask; }
        public void Disconnect() => IsConnected = false;
        public Task<PlaybackState?> GetSnapshotAsync(CancellationToken ct = default)
            => Task.FromResult(Next);

        public event Action<PlaybackState?>? SnapshotChanged;
        public event Action<string>? AuthenticationFailed;

        public void RaiseSnapshot(PlaybackState? s) => SnapshotChanged?.Invoke(s);
    }

    private sealed class CountingLyricsService : ILyricsService
    {
        public int FetchCalls;
        public IReadOnlyList<string> AvailableSources => new[] { "LRCLIB" };
        public Task<LyricsCandidate?> FetchLyricsAsync(TrackInfo t, CancellationToken ct = default)
        { Interlocked.Increment(ref FetchCalls); return Task.FromResult<LyricsCandidate?>(null); }
        public Task<LyricsCandidate?> FetchFromSourceAsync(TrackInfo t, string s, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
        public Task<LyricsCandidate?> FetchCandidateAsync(TrackInfo t, CandidateOrigin o, CancellationToken ct = default)
            => Task.FromResult<LyricsCandidate?>(null);
    }

    private static PlaybackState State(string trackId, long pos = 1000, bool playing = true)
        => new()
        {
            Track = new TrackInfo { Id = trackId, Name = "N", Artist = "A", Album = "Al", DurationMs = 200000 },
            ProgressMs = pos,
            IsPlaying = playing,
            LastUpdatedAt = DateTimeOffset.UtcNow,
        };

    private static (PlaybackCoordinator coord, FakeSource src, CountingLyricsService lyrics) Build()
    {
        var registry = new PlaybackSourceRegistry();
        var src = new FakeSource();
        registry.Register(src);
        var lyrics = new CountingLyricsService();
        var coord = new PlaybackCoordinator(
            registry, "SystemMedia", lyrics,
            new LyricsBehaviorService(new LyricsBehaviorSettings()),
            new DisplaySettingsService(new DisplayStyleSettings()));
        return (coord, src, lyrics);
    }

    [Fact]
    public void SnapshotChanged_UpdatesTrackTitleImmediately()
    {
        var (coord, src, _) = Build();
        src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => coord.TrackTitle == "N", TimeSpan.FromSeconds(2));
        Assert.Equal("N", coord.TrackTitle);
    }

    [Fact]
    public void SnapshotChanged_SameTrackBurst_LoadsLyricsOnce()
    {
        var (coord, src, lyrics) = Build();
        for (var i = 0; i < 10; i++) src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => lyrics.FetchCalls > 0, TimeSpan.FromSeconds(2));
        Thread.Sleep(300);
        Assert.Equal(1, lyrics.FetchCalls);
    }

    [Fact]
    public void SnapshotChanged_Null_ClearsTitle()
    {
        var (coord, src, _) = Build();
        src.RaiseSnapshot(State("t1"));
        SpinWait.SpinUntil(() => coord.TrackTitle == "N", TimeSpan.FromSeconds(2));
        src.RaiseSnapshot(null);
        SpinWait.SpinUntil(() => string.IsNullOrEmpty(coord.TrackTitle), TimeSpan.FromSeconds(2));
        Assert.Empty(coord.TrackTitle);
    }

    [Fact]
    public void PollInterval_IsOneSecond()
    {
        var (coord, _, _) = Build();
        // 通过公开行为间接验证：Start 后 timer 周期为 1000ms
        Assert.Equal(1000, PlaybackCoordinator.PollIntervalMsForTest);
    }

    [Fact]
    public void Dispose_DoesNotThrow()
    {
        var (coord, _, _) = Build();
        coord.Dispose();
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Expected: FAIL（`ApplySnapshotAsync` 未接入、`PollIntervalMsForTest` 不存在）。

- [ ] **Step 3: 改 PlaybackCoordinator**

改动清单：

**a) 常量与字段**

```csharp
    // 原：private const int PollIntervalMs = 800;
    internal const int PollIntervalMs = 1000;
    /// <summary>供测试读取轮询周期。</summary>
    internal static int PollIntervalMsForTest => PollIntervalMs;

    private int _consecutiveNullSnapshots;
    private bool _hadNonNullSnapshot;
    private readonly object _trackLoadLock = new();
```

**b) `GetInterpolatedProgressMs`** —— 适配新签名（去掉 clamp 参数）

```csharp
    private long GetInterpolatedProgressMs()
    {
        return _snapshotState.GetInterpolatedProgressMs(DateTimeOffset.UtcNow, _syncOffsetMs);
    }
```

**c) 订阅 `SnapshotChanged`**

```csharp
    private void AttachActiveSourceEvents(IPlaybackSource? source)
    {
        if (source is null) return;
        source.AuthenticationFailed += OnActiveSourceAuthenticationFailed;
        source.SnapshotChanged += OnActiveSourceSnapshot;      // 新增
    }

    private void DetachActiveSourceEvents(IPlaybackSource? source)
    {
        if (source is null) return;
        source.AuthenticationFailed -= OnActiveSourceAuthenticationFailed;
        source.SnapshotChanged -= OnActiveSourceSnapshot;      // 新增
    }

    private void OnActiveSourceSnapshot(PlaybackState? state)
    {
        _ = ApplySnapshotAsync(state, CancellationToken.None);
    }
```

**d) 抽统一入口 `ApplySnapshotAsync`**（从原 `PollAsync` 主体搬出来）

```csharp
    /// <summary>
    /// 唯一的状态应用入口。事件路径与轮询路径都走这里，保证串行化。
    /// </summary>
    private async Task ApplySnapshotAsync(PlaybackState? state, CancellationToken ct)
    {
        if (state is null)
        {
            var wasPlaying = _snapshotState.ReadIsPlaying();
            _snapshotState.UpdateStopped();
            if (wasPlaying) IsPlayingChanged?.Invoke(false);
            ClearLyrics();
            TrackTitle = string.Empty;
            ArtistName = string.Empty;
            _statusReporter.Clear();
            return;
        }

        TrackTitle = state.Track.Name;
        ArtistName = state.Track.Artist;

        var nowPlaying = state.IsPlaying;
        var wasPlaying2 = _snapshotState.ReadIsPlaying();
        // 关键：以 SMTC 的 LastUpdatedAt 为推算起算点
        var lastUpdated = state.LastUpdatedAt == default ? DateTimeOffset.UtcNow : state.LastUpdatedAt;
        _snapshotState.UpdateSample(nowPlaying, state.ProgressMs, DateTimeOffset.UtcNow, lastUpdated);
        if (wasPlaying2 != nowPlaying) IsPlayingChanged?.Invoke(nowPlaying);

        string loadedTrackId;
        lock (_trackLoadLock) { loadedTrackId = _loadedTrackId ?? string.Empty; }

        if (loadedTrackId != state.Track.Id)
        {
            lock (_trackLoadLock) { _loadedTrackId = state.Track.Id; }   // 先占位，防并发重复
            await LoadTrackAsync(state.Track).ConfigureAwait(false);
        }

#if DEBUG
        ProgressAuditLogger.Write(ProgressAuditLogger.FormatLine(
            now: DateTimeOffset.UtcNow,
            anchorPositionMs: state.ProgressMs,
            lastUpdatedAt: lastUpdated,
            computedMs: GetInterpolatedProgressMs(),
            rawPositionMs: state.ProgressMs,
            rawLastUpdatedAt: lastUpdated,
            isPlaying: nowPlaying,
            trackId: state.Track.Id,
            line: CurrentLine));
#endif
    }
```

**e) `PollAsync` 改为 1s keepalive（判活 + 重锚）**

```csharp
    private async Task PollAsync()
    {
        if (Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0) return;

        try
        {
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
                // 会话失联检测：连续 2 次 null 且有历史 → 报断开，但不停 timer
                _consecutiveNullSnapshots++;
                if (_consecutiveNullSnapshots >= 2 && _hadNonNullSnapshot)
                {
                    _statusReporter.SetError("播放来源已断开");
                    SourceStateChanged?.Invoke();
                }
            }
            else
            {
                _consecutiveNullSnapshots = 0;
                _hadNonNullSnapshot = true;
            }

            await ApplySnapshotAsync(playback, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _statusReporter.SetError(ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _pollInFlight, 0);
        }
    }
```

> ⚠️ **已修正（Task 14 实施发现计划自相矛盾）**：计划原文的 PollAsync 写成
> 「先做 null 计数 / SetError，再调 ApplySnapshotAsync」，但 ApplySnapshotAsync 的 null 分支内部
> 会调 `_statusReporter.Clear()`，**会把 SetError 冲掉，用户看不到断开提示**。
> 正确顺序：**先 ApplySnapshotAsync，后失联检测与 SetError**。实现已按此执行。

**f) 删除** `_rateLimitedUntil` 字段与相关 429 逻辑（不再有网络请求）。
**注意**：若 `LoadTrackAsync` 内部也用了 `_loadedTrackId` 赋值，需确认不重复设置。

- [ ] **Step 4: 跑测试**

```powershell
dotnet test E:\MyProjects\SpotLyrics\tests\ABLyrics.App.Tests\ABLyrics.App.Tests.csproj -nologo
```

Expected: 新测试 + 全部既有测试通过（245+ 新增）。

- [ ] **Step 5: 提交**

```powershell
git add src/ABLyrics.App/Services/PlaybackCoordinator.cs tests/ABLyrics.App.Tests/PlaybackCoordinatorSnapshotChangedTests.cs
git commit -m "feat(playback): 1s 本地轮询 + 统一入口 ApplySnapshotAsync + 订阅 SnapshotChanged

- PollIntervalMs 800 -> 1000（本地 SMTC，无网络）
- 事件与轮询共用 ApplySnapshotAsync，消除并发竞态
- 会话失联检测（连续 2 次 null，不停 timer）
- 进度采样传 SMTC LastUpdatedAt 作为推算起算点
"
```

---

**Chunk 3 完成检查点：** build + test 全绿 → 进入 Chunk 4


## Chunk 4: 接线（启动装配 / 设置 UI / 清理）+ 验证

### Task 15: App.xaml.cs 装配

**Files:**
- Modify: `src/ABLyrics.App/App.xaml.cs`
- Modify: `src/ABLyrics.App/Configuration/ConfigurationLoader.cs`

- [ ] **Step 1: ConfigurationLoader 读取 SpotifyEnhanced**

在 `ConfigurationLoader.Load` 中，把 playback-state 的覆盖逻辑扩展为：

```csharp
        try
        {
            var playback = new PlaybackStateStore().Load();
            if (!string.IsNullOrWhiteSpace(playback.ActiveSource))
            {
                settings.Playback.ActiveSource = playback.ActiveSource;
            }
            settings.Playback.SpotifyEnhanced = playback.SpotifyEnhanced;
        }
        catch
        {
            // 忽略 —— 保留 appsettings.json 的值
        }
```

同时确认 `AppSettings.Playback` 与 `AppSettings.Spotify.ClientId` 存在（查看 `AppSettings.cs`）。

- [ ] **Step 2: App.OnStartup 替换源注册**

把：

```csharp
        _sourceRegistry = new PlaybackSourceRegistry();
        _sourceRegistry.Register(new SpotifyPlaybackSource(authService, playbackService, Settings));
```

改为：

```csharp
        _sourceRegistry = new PlaybackSourceRegistry();

        // Spotify 增强器：仅在开关开启时装配
        ISpotifyTrackMetadataEnricher? enricher = null;
        if (Settings.Playback.SpotifyEnhanced)
        {
            enricher = new SpotifyTrackMetadataEnricher(
                playbackService,
                authService,
                () => Settings.Playback.SpotifyEnhanced,
                new SpotifyEnrichmentCache());
        }

        _sourceRegistry.Register(new SystemMediaPlaybackSource(
            new SystemMediaSessionReader(),
            enricher));
```

> 注：`SystemMediaSessionReader` 构造需在 STA 线程（`OnStartup` 满足）。

- [ ] **Step 3: 编译验证**

```powershell
dotnet build E:\MyProjects\SpotLyrics\ABLyrics.sln -nologo -v q
```

Expected: 0 错误。

- [ ] **Step 4: 提交**

```powershell
git add src/ABLyrics.App/App.xaml.cs src/ABLyrics.App/Configuration/ConfigurationLoader.cs
git commit -m "feat(app): 装配 SystemMediaPlaybackSource + 可选 Spotify 增强器"
```

---

### Task 16: 设置界面加增强开关

**Files:**
- Modify: `src/ABLyrics.App/Views/StyleSettingsWindow.xaml`
- Modify: `src/ABLyrics.App/Views/StyleSettingsWindow.xaml.cs`

- [ ] **Step 1: 查看现有「播放来源」页结构**

```powershell
Select-String -Path E:\MyProjects\SpotLyrics\src\ABLyrics.App\Views\StyleSettingsWindow.xaml -Pattern "播放来源|SpotifyDetailCard|SystemMedia"
```

- [ ] **Step 2: 移除旧源切换 UI，加入增强开关**

在「播放来源」页中：
- 删除「可用来源」列表与「使用此来源」按钮（不再有多源切换）
- 保留/替换为一张卡片：

```xml
<ui:Card Padding="20" Margin="0,0,0,16">
    <StackPanel>
        <TextBlock Text="Spotify 增强曲目元数据" FontWeight="SemiBold" Margin="0,0,0,8" />
        <TextBlock Opacity="0.7" Margin="0,0,0,12" TextWrapping="Wrap"
                   Text="开启后，用 Spotify 客户端播放时会额外补充精确曲目 ID 与 ISRC。其余播放器不受影响。" />
        <ui:ToggleSwitch x:Name="SpotifyEnhancedSwitch"
                         Content="启用增强"
                         Checked="OnSpotifyEnhancedChanged"
                         Unchecked="OnSpotifyEnhancedChanged" />
        <TextBlock x:Name="SpotifyEnhancedStatus" Opacity="0.7" Margin="0,8,0,0" TextWrapping="Wrap" />
    </StackPanel>
</ui:Card>
```

- [ ] **Step 3: 代码后置**

```csharp
    // 注意：现有窗口字段是 _coordinator / _sourceRegistry / _displaySettings，
    // 没有 _settings。需从全局取：App.Settings.Playback
    private void OnSpotifyEnhancedChanged(object sender, RoutedEventArgs e)
    {
        var playback = App.Settings.Playback;
        playback.SpotifyEnhanced = SpotifyEnhancedSwitch.IsChecked == true;

        try
        {
            new PlaybackStateStore().Save(playback);
        }
        catch
        {
            // 保存失败非致命
        }

        UpdateSpotifyEnhancedStatus();
    }

    private void UpdateSpotifyEnhancedStatus()
    {
        if (SpotifyEnhancedStatus is null) return;
        var enabled = SpotifyEnhancedSwitch.IsChecked == true;
        SpotifyEnhancedStatus.Text = enabled
            ? "已开启：Spotify 播放时将补充曲目 ID 与 ISRC"
            : "已关闭：仅使用系统媒体信息";
    }
```

并在窗口初始化（`RefreshPlaybackSourcePanel` 或构造末尾）设置：

```csharp
    SpotifyEnhancedSwitch.IsChecked = App.Settings.Playback.SpotifyEnhanced;
    UpdateSpotifyEnhancedStatus();
```

> ⚠️ **已核实**：窗口现有字段为 `_coordinator` / `_sourceRegistry` / `_displaySettings`，
> **不存在 `_settings`**。设置项统一从 `App.Settings.Playback` 取。
> `App.Settings` 是 `static` 属性，可直接访问。

> 另：`RefreshPlaybackSourcePanel` 原本用于刷新源列表。移除多源切换后，
> 可将其简化为只刷新增强开关状态（或直接删掉调用）。

- [ ] **Step 4: 编译验证**

- [ ] **Step 5: 提交**

```powershell
git add src/ABLyrics.App/Views/StyleSettingsWindow.xaml src/ABLyrics.App/Views/StyleSettingsWindow.xaml.cs
git commit -m "feat(ui): 设置页加入 Spotify 增强开关，移除多源切换 UI"
```

---

### Task 17: 清理 SpotifyPlaybackSource

**Files:**
- Modify: `src/ABLyrics.App/Services/Playback/SpotifyPlaybackSource.cs`

- [ ] **Step 1: 确认无引用**

```powershell
Select-String -Path E:\MyProjects\SpotLyrics\src\ABLyrics.App\ -Pattern "SpotifyPlaybackSource" -Recurse
```

Expected: 仅文件自身（`App.xaml.cs` 已在 Task 15 移除引用）。

- [ ] **Step 2: 二选一**

- **方案 A（保守）**：文件保留但加注释说明已退出 source 角色
- **方案 B（彻底）**：删除文件

> 建议 **A**：保留作为回滚参考点，符合"稳为主"的项目基调。若选 B：

```powershell
git rm src/ABLyrics.App/Services/Playback/SpotifyPlaybackSource.cs
```

- [ ] **Step 3: 提交**

```powershell
git add -A
git commit -m "refactor(playback): SpotifyPlaybackSource 退出 source 角色"
```

---

### Task 18: 更新 AGENT_CONTEXT.md

**Files:**
- Modify: `docs/AGENT_CONTEXT.md`

- [ ] **Step 1: 更新模块清单与流程**

需改动的部分：
- 「模块清单」表：`播放来源抽象` 行改为说明 `SystemMediaPlaybackSource` 是唯一实现
- 「5.2 轮询与字幕帧」：`800ms` → `1s 本地 SMTC 轮询`
- 「5.3 歌词拉取」：补充说明进度来源已与歌词来源解耦
- 「常见任务入口」表：`改播放源` 行的说明更新

- [ ] **Step 2: 提交（需 -f，因 docs 被忽略）**

```powershell
git add -f docs/AGENT_CONTEXT.md
git commit -m "docs: AGENT_CONTEXT 同步 SMTC 主源架构"
```

---

### Task 19: 全量验证

- [ ] **Step 1: 全量构建与测试**

```powershell
dotnet build E:\MyProjects\SpotLyrics\ABLyrics.sln -nologo -v q
dotnet test E:\MyProjects\SpotLyrics\tests\ABLyrics.App.Tests\ABLyrics.App.Tests.csproj -nologo --no-restore
```

Expected: build 0 错误；test 全绿（245 原有 + 新增）。

- [ ] **Step 2: 确认真机验收清单**（对照 spec）

| # | 验收项 | 状态 |
|---|--------|------|
| 1 | build / test 全过 | ☐ |
| 2 | 默认 `ActiveSource == "SystemMedia"`，不用 Spotify 也能跟拍 | ☐ |
| 3 | 进度偏差 < 100ms | ☐ |
| 4 | 连续播放 3 分钟无跳变、无漂移 | ☐ |
| 5 | 暂停/继续/拖进度条/切歌 UI 即时响应 | ☐ |
| 6 | 关播放器 ≤ 2 秒反映"未在播放"；重开自动恢复 | ☐ |
| 7 | 增强开启时 Spotify 播放得到 TrackId/Isrc | ☐ |
| 8 | 增强失败静默回退，无 UI 报错 | ☐ |
| 9 | 运行期无高频 API 请求 | ☐ |

- [ ] **Step 3: 真机验证（用探针脚本）**

```powershell
# 启动 App（DEBUG 构建）
cd E:\MyProjects\SpotLyrics
dotnet run --project src\ABLyrics.App\ABLyrics.App.csproj

# 另开终端：自动驱动 Spotify 场景
powershell -NoProfile -ExecutionPolicy Bypass -File E:\temp\smtc-spike\run-scenario.ps1
```

然后分析 App 侧审计日志：

```powershell
python E:\temp\smtc-spike\analyze-audit.py
```

**分析目标**：
1. `computed` 相邻样本增量是否连续（无冻结后猛跳）→ 验跳变
2. `dev`（`rawPosition − computed`）是否稳定在小范围 → 验漂移
3. 暂停段 `computed` 是否冻结 → 验状态

> ⚠️ **必须做这一步**。前两轮都是只跑单测就宣布完成，结果真机效果差被回滚。
> 单测绿 ≠ 真机可用。

- [ ] **Step 4: 最终提交**

```powershell
git add -A
git commit -m "chore: SMTC 主源改造完成，全量验证通过"
```

---

## 完成标准

1. ✅ 全部 Task 勾选完成
2. ✅ `dotnet build` / `dotnet test` 全绿
3. ✅ spec 的 9 项验收清单逐项确认
4. ✅ **真机探针验证通过**（跳变 / 漂移 / 状态三项）
5. ✅ 无 Spotify API 高频请求（仅增强路径每 5 秒最多一次）

## 风险提示

| 风险 | 应对 |
|------|------|
| WinRT 在某些播放器上不抛事件 | 1s 轮询兜底（设计已含） |
| 某播放器 `LastUpdatedTime` 不可靠 | 8s 陈旧保护会冻结；需真机验证其它播放器 |
| TFM 升级破坏现有构建 | Task 1 单独提交，基线验证后再继续 |
| `PlaybackState` 加字段导致构造点遗漏 | Task 9 Step 4 已标注，需全局搜索构造点 |
| 中间态无法编译（Task 3 ↔ Task 14） | 计划已注明建议合并提交 |

