---
title: SMTC 主源改造（Spotify API 降为可选增强）
date: 2026-09-16
status: accepted
supersedes: 2026-07-28-system-media-playback-source-with-spotify-enhancement-design.md
related:
  - 2026-07-29-event-driven-playback-with-smtc-events-design.md（历史方案，已回滚）
---

# SMTC 主源改造

## 背景

### 现状问题

`PlaybackCoordinator.PollIntervalMs = 800`，每 800ms 调一次 Spotify Web API
（`GET me/player/currently-playing`）。按每天听 8 小时算约 3.6 万次请求，过密：

- 容易触发 Spotify 限流（429）
- 不开 Spotify 客户端 / 用其它播放器时完全无歌词
- 请求密度与实际收益不成比例（进度信息本地就能拿到）

### 目标

把 Spotify Web API 从**唯一数据来源**降为**可选增强项**，主要信息从 SMTC
（Windows 系统媒体传输控件）获取。

### 历史包袱（重要）

这个改造此前**设计并实现过两轮，均被回滚**。本次是第三轮，因此必须先说清
前两轮为什么失败——否则会重蹈覆辙。

| 轮次 | 时间 | 内容 | 结果 |
|------|------|------|------|
| 第 1 轮 | 2026-07-29 | 按 2026-07-28 spec 完成 20 个 Task：SMTC 源 + Spotify 增强 | 回滚 |
| 第 2 轮 | 2026-07-31 | 事件驱动重构：SMTC 事件作主路 + 5s keepalive 兜底 | 回滚 |

用户反馈的问题：**A 进度跳变 + B 进度漂移 + D 状态错乱**。

两轮实现代码仍在 git 对象库中（`git fsck --unreachable` 可捞出），本次已逐份
比对分析。

### 前两轮失败的真实原因

**前提假设错误。** 两轮设计都假定 SMTC 的 `TimelinePropertiesChanged` 是
「timeline 变化触发、频率 1-5Hz」。实测证明这个假设**双重错误**。

**同时叠加了架构缺陷：**（详见「实测数据」与「根因」两节）

## 实测数据（本次 spike 结论）

用独立探针程序（`E:\temp\smtc-spike\`）在 Spotify 桌面版上实测两轮，共 150 秒。
探针订阅 SMTC 三类事件，同时以 250ms 轮询作基线对照。

### 发现 1：`TimelinePropertiesChanged` 是周期心跳，不是变化驱动

```
07:00:29.132  TimelinePropertiesChanged   ←
07:00:33.638  TimelinePropertiesChanged   ← +4506ms
07:00:38.153  TimelinePropertiesChanged   ← +4515ms
07:00:42.667  TimelinePropertiesChanged   ← +4514ms
07:00:47.173  TimelinePropertiesChanged   ← +4506ms
```

- 严格约 **4500ms 一次**，90 秒内 23 次 ≈ **0.22 Hz**
- **暂停时位置完全不变，事件照样触发**

结论：它只是 Spotify 每 4.5 秒例行报个到，**不代表数据有变化**。
第 2 轮把轮询从 800ms 降到 5s、指望事件补足频率，等于把唯一数据源
也降到 5s 一次 → 必然跳变。

### 发现 2：`Position` 只在心跳那一刻刷新

```
03:52:30.745  事件 → Position 59777 → 64289  (Δ+4512ms)
03:52:35.259  事件 → Position 64289 → 68803  (Δ+4514ms)
```

播 4.5 秒，位置跳一次，涨 4.5 秒。**不是连续更新。**

### 发现 3：`LastUpdatedTime` 精确可靠（关键发现）

```
事件 03:52:30.745  →  LastUpdatedTime = 11:52:30.743   差值 2ms
事件 03:52:35.259  →  LastUpdatedTime = 11:52:35.257   差值 2ms
```

稳定播放段内，`Position` 的增量与 `LastUpdatedTime` 的时间增量**严格相等**：

| 区间 | ΔPosition | ΔLastUpdatedTime |
|------|-----------|------------------|
| 1 | 4512ms | 4512ms |
| 2 | 4514ms | 4514ms |
| 3 | 4515ms | 4515ms |

统计偏差：中位 155ms，p90 234ms（该偏差来自探针自身 250ms 轮询的观测误差，
非数据噪声）。

**这说明 `Position` 和 `LastUpdatedTime` 是一对自洽的数据**，
`LastUpdatedTime` 就是 Spotify 采样的真实墙钟时刻。

### 发现 4：状态类事件确实是变化驱动

| 事件 | 行为 |
|------|------|
| `PlaybackInfoChanged` | 暂停 / 继续 时即时触发 |
| `MediaPropertiesChanged` | 切歌时即时触发 |
| 拖动进度条 | `Position` 立即跳变，`LastUpdatedTime` 立即刷新 |

## 根因

### 表面症状与真实根因对照

| 症状 | 真实根因 |
|------|----------|
| **A 跳变** | 没人做本地推算，4.5s 拿到一个点就直接显示；且 `PlaybackSnapshotState` 的插值上限是 `PollIntervalMs × 4 = 3200ms`，小于数据间隔 4.5s → 每轮前 3.2 秒在走、后 1.3 秒冻结，下一拍猛跳 |
| **B 漂移** | 两层插值叠加（`SystemMediaProgressClock` 一层 + `PlaybackSnapshotState` 一层），且每读一次快照就重新设锚点，把已经推算出去的进度又拽回来 |
| **D 状态错乱** | ① 事件处理器是 `async void`，各自读快照、各自触发，到达顺序无保证，旧链接结果可能覆盖新链接；② reader 内部缓存 session 对象（`_session ??=`），切播放器时可能读到旧会话；③ `TryRestoreSessionAsync` 与 `ConnectAsync` 都会订阅 `SessionChanged`，调用两次就订阅两次，事件重复触发 |

**核心结论：SMTC 数据本身可信，前两轮是「架构用错了数据」。**

## 设计

### 总体架构

```
┌─────────────────────────────────────────────────────┐
│ PlaybackCoordinator                                 │
│   · 1s 本地轮询（判活 + 重新对准）                  │
│   · SnapshotChanged 事件（变化驱动）                │
│        └── 两者共用同一入口 ApplySnapshotAsync       │
└───────────────┬─────────────────────────────────────┘
                │ GetSnapshotAsync
┌───────────────▼─────────────────────────────────────┐
│ SystemMediaPlaybackSource : IPlaybackSource（唯一实现）│
│   ├─ SystemMediaSessionReader（WinRT，事件订阅）    │
│   ├─ SnapshotAnchor（Position + LastUpdatedTime）   │
│   └─ ISpotifyTrackMetadataEnricher?（可选增强）     │
└─────────────────────────────────────────────────────┘
```

- `SystemMediaPlaybackSource` 成为**唯一**的 `IPlaybackSource` 实现
- `SpotifyPlaybackSource` **退出 source 角色**；其依赖
  （`SpotifyAuthService` / `SpotifyApiClient` / `SpotifyPlaybackService`）
  保留，供增强器复用
- **不再有网络请求出现在主链路上**

### 进度计算（设计核心）

#### 思路

SMTC 每次报数包含两个值：播到哪里（`Position`）、这个数是何时采的
（`LastUpdatedTime`）。既然这两者自洽，就有：

```
当前进度 = Position + (现在时刻 − LastUpdatedTime)
```

举例：10:00:00 时 SMTC 说「播到 1 分 30 秒，采集于 10:00:00」，
那么 10:00:03 时进度就是 1 分 33 秒——无需再次询问 SMTC。

播放暂停时不累加，直接取 `Position`。

#### 锚点

```csharp
record SnapshotAnchor(long PositionMs, DateTimeOffset LastUpdatedAt, bool IsPlaying);
```

锚点**只在收到新采样或新事件时更新**，不在每次读取时更新。

#### 计算公式

```csharp
if (!IsPlaying)
    return Anchor.PositionMs - syncOffsetMs;

var elapsed = now - Anchor.LastUpdatedAt;

// 防时钟回拨：不应倒退
if (elapsed < 0) elapsed = 0;

// 保险：太久没收到新数据，则冻结在推算上限（锚点 + 8s）。
// 不继续累加（假数据），也绝不回退（回退会造成进度条倒退）。
var trusted = Math.Min(elapsed, MaxTrustedStalenessMs);

return Anchor.PositionMs + trusted - syncOffsetMs;
```

#### 与现状的三处差异

| | 现状 | 改为 |
|---|------|------|
| 从哪一刻起算 | coordinator 收到数据的时刻 | SMTC 采数据的时刻（`LastUpdatedTime`） |
| 最多能往前跟多久 | `PollIntervalMs × 4 = 3200ms` | `MaxTrustedStalenessMs = 8000ms` |
| 后果 | 每 4.5 秒里，走 3.2 秒、冻 1.3 秒 → 一顿一顿 | 平滑 |

**`MaxTrustedStalenessMs = 8000` 的取值理由**：正常数据每 4.5 秒来一次，
8 秒约为其两倍，留有一次轮询周期的余量。超过 8 秒说明采样已停
（会话失联或事件断流），此时继续累加会让进度越来越离谱；
停住最多是暂时不动，下一秒轮询就会重新对准。

**注意：删除 `interpolationClampMs` 相关逻辑**（`PollIntervalMs × 4`），
它是跳变的直接元凶。

### 单一入口与并发模型

统一入口：

```csharp
private async Task ApplySnapshotAsync(PlaybackState? state, CancellationToken ct)
```

事件路径与轮询路径**都**调用它，内部串行化。前两轮的并发缺陷逐一处置：

| 原缺陷 | 处置 |
|--------|------|
| 事件处理器各自读快照、触发顺序无保障 | 事件只投递信号，统一交给 `ApplySnapshotAsync` |
| 两条路径同时设锚点，互相覆盖 | 设锚点只发生在 source 内部读取时；coordinator 不再持有时钟对象 |
| reader 缓存 session，切播放器读旧会话 | 每次从 manager 取当前会话；`CurrentSessionChanged` 时重建订阅 |
| 恢复与连接重复订阅 | 订阅收敛到幂等的 `StartWatching()`（已订阅则直接返回） |

另加一道：`ApplySnapshotAsync` 内用 `_trackLoadLock` 保护 `_loadedTrackId`
的「判断后再赋值」，防止切歌时并发重复拉取歌词。

### 采样频率

- **事件**：变化驱动（暂停 / 继续 / 切歌 / 拖动进度条），即时
- **轮询**：**1 秒**一次，读本地 SMTC，**不产生网络请求**
  - 作用一：判活（会话是否还在）
  - 作用二：长时间无事件时重新对准
- 原 800ms Spotify API 轮询**取消**

1 秒是用户指定的值。因为读的是本地接口，无网络开销、无限流风险。

### Spotify 增强（可选）

**定位**：不进主链路，失败静默。

**生效条件**（全部满足才增强）：
1. AUMID 含 `Spotify`
2. 增强开关已开启
3. 已登录 Spotify
4. Spotify 返回的曲名与 SMTC 曲名严格一致

**增强内容**：仅覆盖 `TrackId` 与 `Isrc`，其余字段保留 SMTC 原值。

**缓存**：5 秒 TTL，**失败结果也缓存**（避免 5 秒内重复判定）。

**超时**：2 秒独立超时（独立于全局 HttpClient 默认值）。

**失败处理**：静默回退 SMTC 元数据，不产生任何 UI 报错。

**开关默认值**：**开启**（用户以 Spotify 为主）。

**请求量对比**：Spotify 播放时每 5 秒最多 1 次请求（且仅在切歌后重新计算缓存），
对比现状 800ms 一次，下降约 6 倍以上。

### 错误边界

| 场景 | 行为 |
|------|------|
| SMTC 无会话 | `GetSnapshotAsync` 返回 null → 「未在播放」 |
| 曲名与艺人皆空 | 视为不可用 → null |
| 会话失联（关播放器） | 1 秒轮询连续 2 次 null → 报「播放来源已断开」；**不停止轮询**，等用户重开播放器自动恢复 |
| 超过 8 秒无新数据 | 进度停在原地，不继续累加 |
| Spotify 增强失败或超时 | 静默回退 SMTC 元数据 |
| 认证失效（仅 Spotify 增强路径） | 停用增强，不影响 SMTC 主链路 |

## 测试策略

### 纯逻辑单测（TDD，主要保障）

用 fake 替身覆盖全部逻辑，不依赖真机：

| 测试类 | 覆盖点 |
|--------|--------|
| 锚点插值 | 播放累加、暂停取原值、从 `LastUpdatedTime` 起算 |
| 陈旧保护 | 超过 8 秒冻结、未超过正常累加、恢复后重新对准 |
| 会话解析 | 无会话、曲名艺人残缺、切会话 |
| 切歌检测 | 曲目 ID 变化触发加载、同曲不重复加载、并发同曲只加载一次 |
| 订阅幂等 | 重复调用 `StartWatching()` 不产生重复订阅 |
| 增强器 | 四个生效条件各自不满足时的回退、缓存命中与失效、超时降级 |
| 单一入口 | 事件与轮询都经由 `ApplySnapshotAsync` |

### 真机验证

WinRT 实现仅做编译验证；真机行为由探针脚本辅助
（`E:\temp\smtc-spike\` 可回放场景、经 AutoHotkey 自动驱动 Spotify）。

### 回归

现有 245 个测试保持通过；`PlaybackCoordinatorActiveSourceTests`
断言 `ActiveSource == "SystemMedia"`。

## 文件清单

### 新建

- `src/ABLyrics.App/Models/SmtcTrackKey.cs`
- `src/ABLyrics.App/Services/Playback/ISystemMediaSessionReader.cs`
- `src/ABLyrics.App/Services/Playback/SystemMediaSessionReader.cs`（WinRT）
- `src/ABLyrics.App/Services/Playback/SystemMediaSessionSnapshot.cs`
- `src/ABLyrics.App/Services/Playback/SystemMediaPlaybackSource.cs`
- `src/ABLyrics.App/Services/Playback/ISpotifyTrackMetadataEnricher.cs`
- `src/ABLyrics.App/Services/Playback/SpotifyTrackMetadataEnricher.cs`
- `src/ABLyrics.App/Services/Playback/SpotifyEnrichmentCache.cs`
- 对应测试文件

### 修改

- `src/ABLyrics.App/ABLyrics.App.csproj`（TFM → `net8.0-windows10.0.19041.0`）
- `tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj`（TFM 同步）
- `src/ABLyrics.App/Services/PlaybackSnapshotState.cs`（精确插值 + 陈旧保护，删除 clamp）
- `src/ABLyrics.App/Services/PlaybackCoordinator.cs`（1 秒轮询、统一入口、并发处置）
- `src/ABLyrics.App/Configuration/PlaybackSettings.cs`（增 `SpotifyEnhanced`）
- `src/ABLyrics.App/Configuration/PlaybackStateStore.cs`（迁移逻辑）
- `src/ABLyrics.App/App.xaml.cs`（注册 SMTC 源）
- `src/ABLyrics.App/Views/StyleSettingsWindow.xaml(.cs)`（增强开关）

### 废弃

- `src/ABLyrics.App/Services/Playback/SpotifyPlaybackSource.cs`（退出 source 角色）

## 非目标

- 不修改歌词搜索 / 匹配逻辑
- 不做 Spotify 播放控制（播放 / 暂停 / 切歌）
- 不做多账号 Spotify 切换
- 不做增强缓存的持久化（重启清空）

## 验收清单

1. `dotnet build` / `dotnet test` 全过
2. 默认配置下 `ActiveSource == "SystemMedia"`，不用 Spotify 也能跟拍歌词
3. 歌词进度与播放器实际进度偏差 < 100ms（对比现状 800ms 采样）
4. 连续播放 3 分钟，歌词无跳变、无漂移
5. 暂停 / 继续 / 拖动进度条 / 切歌，UI 即时响应
6. 关闭播放器 ≤ 2 秒内 UI 反映「未在播放」；重开播放器自动恢复
7. 开启 Spotify 增强且已登录时，Spotify 播放可获得 TrackId / Isrc
8. 增强失败或超时时，静默回退，无 UI 报错
9. 运行期间无 Spotify API 高频请求（仅增强路径每 5 秒最多一次）
