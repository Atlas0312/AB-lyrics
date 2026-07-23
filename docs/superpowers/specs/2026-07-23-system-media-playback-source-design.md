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

1. 新增第二个播放来源 **「系统媒体」**，与 Spotify 在 **设置 → 播放来源** 中并列，可切换、可持久化。
2. 读取 Windows 系统媒体会话（任务栏/媒体控件当前展示的那一路），得到曲名、歌手、进度、是否在播。
3. 进度策略以歌词跟拍靠谱为准：读系统时间轴 + 播放中本地推算 + 时间轴变化时校正。
4. 不改歌词搜索/匹配逻辑；曲目信息仍走现有 `PlaybackState` → 歌词加载链路。

明确不做：

- 系统媒体内部按 App 锁定某播放器（无会话选择 UI）。
- 通过本应用控制播放/暂停/切歌。
- 把系统媒体做成 Spotify 的自动兜底（必须用户主动选用来源）。

## 用户可见行为

1. **设置 → 播放来源** 列表中出现「系统媒体」；点「使用此来源」并连接后，歌词跟随系统当前媒体。
2. 默认跟随系统「当前会话」（与系统媒体控件一致）；无当前会话时，可回退到第一个带曲目信息的会话。
3. 切回 Spotify 仍在同一设置页完成；活动来源写入既有 `playback-state.json` / `Playback.ActiveSource`。
4. 未在播放或读不到可用曲目时，状态类似现有「未在播放」，不猜测假数据。
5. **即使用 Spotify 客户端播放**，选「系统媒体」一般也能跟踪（Spotify 也会上报系统媒体会话），但进度与元数据通常不如 Spotify Web API 来源准确（缺稳定 track id / ISRC、时间轴更新频率因播放器而异）。规格确认：这是预期行为，不是缺陷。

设置文案要点：

- 显示名：**系统媒体**
- 已连接 / 未连接 / 不可用（当前系统不支持时极少见）
- 无需账号登录；可选一行说明：「跟随 Windows 系统媒体控件当前播放」
- 不复用 Spotify 细则卡（无「退出登录」）

## 设计（实现要点）

### 1. 架构

新增 `SystemMediaPlaybackSource : IPlaybackSource`，并在 `App.OnStartup` 注册到既有
`PlaybackSourceRegistry`（Spotify 之后）。`PlaybackCoordinator` 轮询 `GetSnapshotAsync` 的路径不变。

建议拆分（便于单测）：

- `SystemMediaPlaybackSource` — 对外契约、连接生命周期、事件转发
- `SystemMediaSessionReader`（internal）— 取会话、读媒体属性与时间轴
- `SystemMediaProgressClock`（internal）— 墙钟推算与校正

### 2. `IPlaybackSource` 映射

| 成员 | 行为 |
|------|------|
| `Id` | `"SystemMedia"` |
| `DisplayName` | `"系统媒体"` |
| `IsAvailable` | 能创建/请求到 `GlobalSystemMediaTransportControlsSessionManager` 则为 true |
| `ConnectAsync` / `TryRestoreSessionAsync` | 请求并缓存 SessionManager，订阅会话/媒体属性/时间轴变更；无 OAuth；恢复与连接语义相同（有管理器即成功） |
| `Disconnect` | 取消订阅、释放引用；`IsConnected = false` |
| `GetSnapshotAsync` | 读当前会话 → `PlaybackState`；无可用会话返回 `null` |
| `SnapshotChanged` | 曲目或会话变化时可触发（可选加速换歌；Coordinator 仍以轮询为主） |
| `AuthenticationFailed` | 不触发 |

`TrackInfo` 填充约定：

- `Name` / `Artist` / `Album` / `DurationMs`：来自媒体属性与时间轴（缺则空或 0）
- `Id`：无稳定平台 id 时用合成键（如 `AppId|Title|Artist` 的规范化字符串），保证换歌能触发歌词重载
- `Isrc`：通常为 null

### 3. 会话与进度

- 会话：优先 `GetCurrentSession()`；若无，则扫会话列表取第一个具备非空标题（或标题+艺术家）的会话。
- 进度：每次快照读取时间轴位置；`IsPlaying` 时用墙钟自上次锚点推算；收到时间轴/属性变更时重锚校正。暂停时冻结推算。
- 工程依赖：将 App 目标框架升到带 Windows 10 SDK 的 TFM（如 `net8.0-windows10.0.19041.0`），以使用 `Windows.Media.Control` WinRT API。

### 4. UI 与持久化

- 「播放来源」页：通用列表已按 `registry.All` 渲染，「使用此来源 / 连接 / 断开」对系统媒体同样适用。
- 仅当活动源为 `SpotifyPlaybackSource` 时显示 Spotify 细则卡（现状保持）；系统媒体可用一行说明替代，不做登录卡。
- `ActiveSource = "SystemMedia"` 走现有 `SetActiveSourceAsync` + `PlaybackStateStore`。

### 5. 错误边界

- 无会话 / 无曲目 → `GetSnapshotAsync` 返回 `null` → 现有「未在播放」路径。
- 元数据残缺：有标题则仍产出快照；标题与艺术家皆空则视为不可用（返回 `null`）。
- Connect/读取异常：状态文案反映原因；`DevExceptionReporter` 仅用于用户主动点击连接失败（与现有一致）。
- 不支持的系统：`IsAvailable = false`，列表显示不可用。

### 6. 测试

- `SystemMediaProgressClock` 纯逻辑单测：播放推算、暂停冻结、时间轴校正、越界钳制。
- `SystemMediaPlaybackSource` 用 fake reader：无会话 → null；有会话 → 字段映射；Connect/Disconnect 切换 `IsConnected`。
- 注册：`App` 启动路径或 registry 测试确认 `SystemMedia` 可被 `Get`。
- 不强制在 CI 机上调用真实 WinRT 会话（可抽象 reader 接口避开）。

### 7. 文件清单（预期）

- `Services/Playback/SystemMediaPlaybackSource.cs`（及 reader / progress clock）
- `App.xaml.cs` — Register
- `ABLyrics.App.csproj` — TFM（若需要）
- `Views/StyleSettingsWindow.*` — 可选系统媒体说明文案
- `README.md` — 播放来源说明补充系统媒体
- `tests/...` — ProgressClock / Source 单测

## 验收清单

1. 设置中可在 Spotify ↔ 系统媒体之间切换，重启后恢复上次来源。
2. 非 Spotify 播放器播放时，选用系统媒体可加载歌词并大致跟拍。
3. Spotify 客户端播放时，选用系统媒体亦可跟踪（允许精度不如 Spotify 源）。
4. 停播提示合理；换歌后能重新匹配歌词。
5. 切回 Spotify 后行为与现网一致。
6. `dotnet build` / `dotnet test` 通过。
