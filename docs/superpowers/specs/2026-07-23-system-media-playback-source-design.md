---
title: 系统媒体播放信息源
date: 2026-07-23
status: proposed
---

# 系统媒体播放信息源

## 背景与目标

ABLyrics 已将「当前播放」抽象为可插拔的 `IPlaybackSource`，目前仅有 Spotify（Web API）。
用户希望在不登录 Spotify、或使用其他播放器时，也能根据系统正在播放的内容同步歌词。

本期目标：

1. 新增第二个播放来源 **「系统媒体」**，与 Spotify 在 **设置 → 播放来源** 中并列，可切换、可持久化（活动来源本身仍持久化）。
2. 读取 Windows 系统媒体会话，得到曲名、歌手、进度、是否在播。
3. 进度策略以歌词跟拍靠谱为准：读系统时间轴 + 播放中本地推算 + 时间轴变化时校正。
4. 在系统媒体细则区提供 **指定 App**：默认跟随系统；可临时锁定某个正在出现的媒体 App，**仅本次运行有效**，重启后回到跟随系统。
5. 不改歌词搜索/匹配逻辑；曲目信息仍走现有 `PlaybackState` → 歌词加载链路。

明确不做：

- 将「指定 App」写入配置文件 / 跨启动持久化（锁定只活在内存里）。
- 通过本应用控制播放/暂停/切歌。
- 把系统媒体做成 Spotify 的自动兜底（必须用户主动选用来源）。

## 用户可见行为

1. **设置 → 播放来源** 列表中出现「系统媒体」；点「使用此来源」并连接后，默认跟随系统当前媒体。
2. 当活动来源为系统媒体时，显示与 Spotify 登录卡同级的 **系统媒体细则卡**：
   - 说明：跟随 Windows 系统媒体控件。
   - **媒体 App** 选择：第一项为「跟随系统（默认）」；其下列出当前能读到的媒体会话（显示友好名，如 Spotify、QQ音乐）。
   - 选中某个 App 后，只跟该 App 的会话；其它播放器在播也不抢歌词。
   - 所选 App 暂时没开 / 没有会话：视为未在播放（不自动改回跟随系统，除非用户手动改回）。
   - **重启应用后**：锁定清除，回到「跟随系统」。切换到 Spotify 再切回系统媒体时，同样回到「跟随系统」（锁定不跨来源切换保留——实现上锁定存在 source 实例内存即可；若实例未销毁则「切走再切回仍保留本次锁定」也可接受，但 **进程重启必须清除**）。
3. 切回 Spotify 仍在同一设置页完成；活动来源（Spotify / SystemMedia）写入既有 `playback-state.json`。
4. 未在播放或读不到可用曲目时，状态类似现有「未在播放」。
5. **即使用 Spotify 客户端播放**，选「系统媒体」一般也能跟踪，但进度与元数据通常不如 Spotify Web API 来源准确。规格确认：这是预期行为，不是缺陷。多开播放器时，用「指定 App」避免互抢。

设置文案要点：

- 显示名：**系统媒体**
- 细则卡标题可与 Spotify 卡对称（如「系统媒体」）
- App 下拉/列表：`跟随系统（默认）` + 当前会话列表（无会话时仅显示跟随系统，可附灰字「暂无其它媒体会话」）

## 设计（实现要点）

### 1. 架构

新增 `SystemMediaPlaybackSource : IPlaybackSource`，并在 `App.OnStartup` 注册到既有
`PlaybackSourceRegistry`（Spotify 之后）。`PlaybackCoordinator` 轮询 `GetSnapshotAsync` 的路径不变。

建议拆分（便于单测）：

- `SystemMediaPlaybackSource` — 对外契约、连接生命周期、**PreferredAppId（内存，可空=跟随系统）**、事件转发
- `SystemMediaSessionReader`（internal）— 列会话、按偏好解析会话、读媒体属性与时间轴
- `SystemMediaProgressClock`（internal）— 墙钟推算与校正

### 2. `IPlaybackSource` 映射

| 成员 | 行为 |
|------|------|
| `Id` | `"SystemMedia"` |
| `DisplayName` | `"系统媒体"` |
| `IsAvailable` | 能创建/请求到 `GlobalSystemMediaTransportControlsSessionManager` 则为 true |
| `ConnectAsync` / `TryRestoreSessionAsync` | 请求并缓存 SessionManager，订阅会话列表/媒体属性/时间轴变更；无 OAuth |
| `Disconnect` | 取消订阅、释放引用；`IsConnected = false`；可同时清空 PreferredAppId（或保留到进程结束——二选一：推荐 Disconnect 不清空锁定，仅进程重启清空，避免误点断开丢选择；**进程重启必清空**） |
| `GetSnapshotAsync` | 按会话解析规则取会话 → `PlaybackState`；无可用会话返回 `null` |
| `SnapshotChanged` | 曲目或会话变化时可触发 |
| `AuthenticationFailed` | 不触发 |

系统媒体专有 API（供设置页绑定，不必塞进 `IPlaybackSource`）：

- `string? PreferredAppId { get; set; }` — null/空 = 跟随系统；非空 = 锁定 `SourceAppUserModelId`（或等价稳定键）
- `IReadOnlyList<SystemMediaAppOption> GetAvailableApps()` — 当前会话列表（Id + DisplayName）；设置页刷新时调用
- 可选：`event Action? AvailableAppsChanged` — 会话出现/消失时刷新下拉

`TrackInfo` 填充约定：

- `Name` / `Artist` / `Album` / `DurationMs`：来自媒体属性与时间轴（缺则空或 0）
- `Id`：无稳定平台 id 时用合成键（如 `AppId|Title|Artist`），保证换歌能触发歌词重载
- `Isrc`：通常为 null

### 3. 会话解析与进度

会话解析顺序：

1. 若 `PreferredAppId` 有值：在会话列表中找匹配 App；找到则用该会话；找不到 → `null` 快照（未在播放），**不**回退到其它 App。
2. 若跟随系统：优先 `GetCurrentSession()`；若无，则扫列表取第一个具备非空标题（或标题+艺术家）的会话。

进度：每次快照读取时间轴位置；`IsPlaying` 时用墙钟自上次锚点推算；收到时间轴/属性变更时重锚校正。暂停时冻结推算。换锁定 App 或换会话时重置进度时钟。

工程依赖：将 App 目标框架升到带 Windows 10 SDK 的 TFM（如 `net8.0-windows10.0.19041.0`），以使用 `Windows.Media.Control` WinRT API。

### 4. UI 与持久化

- 「播放来源」页：通用列表 + 连接/断开；活动源为 Spotify 时显示 Spotify 细则卡（现状）。
- 活动源为 `SystemMediaPlaybackSource` 时显示 **SystemMediaDetailCard**（与 Spotify 卡互斥可见）：
  - 状态说明
  - ComboBox / List：跟随系统 + `GetAvailableApps()`
  - 选择变更 → 写 `PreferredAppId`（仅内存）
- **不**把 PreferredAppId 写入 `playback-state.json` / `appsettings.json`。
- `ActiveSource = "SystemMedia"` 仍走现有 `SetActiveSourceAsync` + `PlaybackStateStore`。

### 5. 错误边界

- 无会话 / 锁定 App 不在线 / 无曲目 → `GetSnapshotAsync` 返回 `null` → 「未在播放」。
- 元数据残缺：有标题则仍产出快照；标题与艺术家皆空则视为不可用（返回 `null`）。
- Connect/读取异常：状态文案反映原因；用户点击连接失败可用 `DevExceptionReporter`。
- 不支持的系统：`IsAvailable = false`。

### 6. 测试

- `SystemMediaProgressClock`：播放推算、暂停冻结、时间轴校正、越界钳制。
- 会话解析：跟随系统 / 锁定命中 / 锁定未命中不回退 / 列表枚举。
- `PreferredAppId` 默认 null；不参与持久化 store 的断言（store 往返不含该字段）。
- 不强制 CI 调用真实 WinRT（fake reader）。

### 7. 文件清单（预期）

- `Services/Playback/SystemMediaPlaybackSource.cs`（及 reader / progress clock / app option 模型）
- `App.xaml.cs` — Register
- `ABLyrics.App.csproj` — TFM（若需要）
- `Views/StyleSettingsWindow.xaml(.cs)` — SystemMediaDetailCard + App 选择
- `README.md` — 补充系统媒体与指定 App（说明重启后恢复跟随系统）
- `tests/...` — ProgressClock / 会话解析 / Source 单测

## 验收清单

1. 设置中可在 Spotify ↔ 系统媒体之间切换，重启后恢复上次**来源**（非 App 锁定）。
2. 系统媒体细则卡可选「跟随系统」或当前某个媒体 App；锁定后其它播放器不抢歌词。
3. 锁定的 App 未运行时显示未在播放；手动改回跟随系统后恢复自动跟随。
4. **重启应用后** App 选择回到「跟随系统」。
5. 非 Spotify 播放器 + 系统媒体可加载歌词并大致跟拍；Spotify 客户端 + 系统媒体亦可跟踪（允许精度较差）。
6. 切回 Spotify 后行为与现网一致。
7. `dotnet build` / `dotnet test` 通过。
