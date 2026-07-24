# 歌词加载状态中间显示设计

日期：2026-07-24  
状态：已批准

## 需求

歌词加载过程中（网络请求、收到结果、出错），在 AppBar 的「歌词」与「歌词源标签」之间新增一列状态文本，让用户看到当前加载到哪一步、是否成功、失败原因。

### 触发场景

- 切歌、刷新（🔄 按钮）、Spotify 重连、定时轮询触发重新抓歌词
- 走 LRCLIB → Netease → Local 兜底链的每一步
- LRCLIB 命中 plain-only（不算成功）后的回落
- Override 覆盖项加载失败

### 触发源

| 源 | 是否触发状态文本 | 备注 |
|---|---|---|
| LRCLIB | ✅ | 必有网络请求 |
| Netease | ✅（如配置了 `MUSIC_U`） | 必有网络请求 |
| Local | ✅ | 失败时显示「本地未找到歌词」，命中时无需文本（歌词已显示） |
| 覆盖项 | ✅ | 仅失败时显示「覆盖项源暂不可用…」 |

## 非目标

- 不改 Overlay（悬浮歌词）模式 —— 暂停开发；本次顺带在托盘菜单移除入口
- 不改 `LoadingFlash` 边框脉冲动画 —— 与状态文本并用，视觉互补
- 不改 `LyricsCandidatePickerWindow` 候选窗口的 `StatusText`（已存在的独立 UI）
- 不在状态列加 spinner / icon / 颜色态 —— 当前规格只用文本

## 方案

### 视觉结构

AppBar 当前 3 列：

```
┌─────────────────────────────────────────────────────────┐
│  TrackInfo    LyricsPanel           Refresh + SourceTag  │
└─────────────────────────────────────────────────────────┘
```

新增为 4 列（在歌词与源标签之间）：

```
┌──────────────────────────────────────────────────────────────────┐
│  TrackInfo    LyricsPanel       StatusText    Refresh + SourceTag │
└──────────────────────────────────────────────────────────────────┘
```

- 新列默认 `Visibility=Collapsed`（歌词列吃满 * 宽度）
- 有消息时 `Visibility=Visible`，`MaxWidth=200`，歌词列相应收窄
- 字号 `style.FontSize * 0.62`，`ForegroundOpacity` 透明度（次要信息层级）
- 单行 `TextTrimming="CharacterEllipsis"`

### 状态消息清单（沿用现有文案）

| 触发时机 | 中间列显示 | 持续 |
|---|---|---|
| LRCLIB 开始抓取 | `正在尝试 LRCLIB…` | 直到结果 |
| LRCLIB 命中同步歌词（成功） | `正在尝试 LRCLIB…`（保留 2 秒后清空） | 2 秒 |
| LRCLIB 无同步歌词（仅 plain / 404） | `lrclib 未找到歌词` | **保留**，直到下一步变化 |
| 回落 Netease 开始抓取 | `正在尝试 Netease…` | 直到结果 |
| Netease 命中 | `正在尝试 Netease…`（保留 2 秒后清空） | 2 秒 |
| Netease 无歌词 | `Netease 未找到歌词` | **保留**，直到下一步变化 |
| 落到 Local 查找 | （不显示瞬时文本，原 `ShouldFlashFor` 行为） | — |
| Local 无文件 | `本地未找到歌词` | **保留** |
| 全部失败 | `暂无歌词` | **保留** |
| Override 加载失败 | `覆盖项源暂不可用，请稍候重试` | **保留** |
| Spotify 限流中 | `Spotify 限流中…` | **保留** |

> 文案来源：进行中与终态文案全部沿用 `PlaybackCoordinator.BuildLoadingMessage` / `ResolveFinalStatusText` 现有的字符串；新增的是单源未命中的 `X 未找到歌词` 三条（来自用户最初举例）。

### 自动清空机制

- 成功路径：抓取完成 → 不立即清空当前 `StatusText`，而是延迟 2 秒清空。延迟期间保持当前文案（多数情况下就是 `正在尝试 X…`）。
- 失败路径：抓取失败 → 立即切换到失败文案，**不**清空。
- 下一次加载开始：清空上一次的「成功 2 秒待清空」计时器，立即覆盖新文案。

实现位置：UI 宿主（`LyricsHostLifecycle`）持有 `DispatcherTimer`；`PlaybackCoordinator` 暴露 `ScheduleStatusAutoClear()` 命令，宿主订阅执行。失败路径不调用此命令 → 不调度 → 文本保留。

### 状态消息产生点

集中到一个新组件 `LyricsStatusReporter`：

| API | 用途 | 行为 |
|---|---|---|
| `SetStep(string source)` | 进入某源抓取阶段 | 文案 = `正在尝试 {source}…`；若有进行中的 2 秒计时器则取消 |
| `MarkSuccess(string source)` | 该源命中 | 调度 2 秒后清空；当前文本保持 |
| `SetFailure(string source, FailureKind kind)` | 该源未命中 / 解析失败 | 文案立即覆盖；不调度清空 |
| `ScheduleAutoClear` 事件 | UI 订阅 | 由宿主在 2 秒后清空 `StatusText` |
| `CancelAutoClear()` | 强制取消待清空计时器 | 新步骤进入时调用，避免「成功 2 秒后清空」被打断 |

`PlaybackCoordinator.LoadLyricsAsync` 各分支替换为调用 reporter（不在 coordinator 里继续维护字符串映射）。

### 托盘菜单变更（顺手做）

从 `App.xaml.cs` 的 `BuildTrayContextMenu` 删除 `悬浮歌词` 项，并删除：
- `_overlayToggle` 字段
- `ToggleOverlay()` 方法
- `UpdateMenuStates` 里的 `_overlayToggle.Checked = _overlayWindow is not null`
- `OnExit` 里的 `_overlayWindow?.Close()`

`OverlayWindow.xaml` / `OverlayWindow.xaml.cs`、`LyricsStyleApplier.ApplyOverlay`、`LyricsLayoutController.ApplyOverlayLayout` **保留**（未来启用只需恢复上述 4 处）。

`Ui.DefaultMode` 配置保留，默认 `AppBar`。

### 绑定方式

AppBar XAML 的 `StatusText` 直接绑 `DataContext.StatusText`（已有属性），由 `LyricsHostLifecycle` 监听 `StatusText` 变化并触发 `StatusPanel.Visibility` 切换：

- 空字符串 → `Collapsed`
- 非空 → `Visible`

## 成功标准

| 场景 | 期望 |
|---|---|
| 切歌播放 LRCLIB 命中的歌 | 中间列短暂出现 `正在尝试 LRCLIB…` 后 2 秒清空；歌词正常显示 |
| LRCLIB 无该曲 | 中间列显示 `lrclib 未找到歌词` 直到下一步 |
| LRCLIB miss → Netease 命中 | 中间列依次：`正在尝试 LRCLIB…` → `lrclib 未找到歌词` → `正在尝试 Netease…` → 2 秒后清空 |
| 全部源都没找到 | 中间列依次：`lrclib 未找到歌词` → `Netease 未找到歌词` → `本地未找到歌词` → `暂无歌词` |
| 点击 🔄 刷新 | 中间列立刻按当前 source 重新走上述流程 |
| Override 加载失败 | 中间列显示 `覆盖项源暂不可用…`，不自动清空 |
| 启动 / 无曲目 | 中间列始终隐藏 |
| 托盘菜单 | 不再出现「悬浮歌词」项 |

## 文件变更（预期）

### 修改
- `src/ABLyrics.App/Views/AppBarWindow.xaml` — 加第 3 列 + `StatusText` 绑定
- `src/ABLyrics.App/Views/AppBarWindow.xaml.cs` — 传递 `StatusText` 给 `LyricsStyleApplier.ApplyAppBar`
- `src/ABLyrics.App/Views/LyricsStyleApplier.cs` — 新增 `ApplyStatusText` 入口
- `src/ABLyrics.App/Views/LyricsLayoutController.cs` — `ApplyAppBarLayout` 多接 `statusPanel` 参数
- `src/ABLyrics.App/Views/LyricsHostLifecycle.cs` — 宿主 `DispatcherTimer` + 可见性切换
- `src/ABLyrics.App/Services/PlaybackCoordinator.cs` — 替换文案产出方式为 `LyricsStatusReporter` 调用
- `src/ABLyrics.App/App.xaml.cs` — 删除 Overlay 入口相关代码
- `tests/ABLyrics.App.Tests/LoadLyricsAsyncMatrixTests.cs` — 更新期望文案；新增成功路径触发自动清空的断言

### 新增
- `src/ABLyrics.App/Services/LyricsStatusReporter.cs` — 文案映射 + 调度事件
- `tests/ABLyrics.App.Tests/LyricsStatusReporterTests.cs` — 文案颗粒度 + 自动清空调度
- `tests/ABLyrics.App.Tests/LyricsLayoutControllerTests.cs` — `ApplyAppBarLayout` 可见性切换

### 不动
- `OverlayWindow.xaml(.cs)`、`LyricsStyleApplier.ApplyOverlay`、`LyricsLayoutController.ApplyOverlayLayout`、`Ui.DefaultMode` 配置

## 与现有能力的关系

- `PlaybackCoordinator.StatusText` 已经是「中文状态消息」通道 —— 本次扩展其文案颗粒度，新增自动清空语义；不动外部接口
- `LyricsCandidatePickerWindow` 的 `StatusText` 是独立 UI（候选窗口自带），不受影响
- `LoadingFlash` 边框脉冲（蓝色边框呼吸）保留 —— 它与状态文本并用：边框表示「正在」，文本说明「在哪一步、是否成功」