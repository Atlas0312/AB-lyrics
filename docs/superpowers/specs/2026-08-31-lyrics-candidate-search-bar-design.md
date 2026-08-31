---
title: 歌词版本选择窗口搜索栏与标题栏改造
date: 2026-08-31
status: approved
---

# 歌词版本选择窗口搜索栏与标题栏改造

## 背景与目标

`LyricsCandidatePickerWindow`（选歌词版本窗口）当前**没有搜索栏**：每次打开/切歌/刷新都直接用**当前播放曲目**的元数据（track_name/artist_name/album_name）自动搜索 LRCLIB。用户无法干预搜索关键词，导致：

- lrclib 搜索有时失效：例如曲名是简体但库里只入繁体、元数据带奇怪后缀、音译名搜不到
- 网易云同样可能 get 拿不到或拿到不对
- 用户没有手动纠正路径

本期目标（按用户明确要求收敛）：
1. 窗口**锁定打开时的那首歌**，切歌不影响窗口内容与搜索状态
2. 标题栏显示锁定歌曲信息，并补上**最小化 + 关闭**两个窗口控制按钮
3. 内容区新增**一个综合搜索框 + 搜索按钮**（回车也可触发），去掉"刷新"按钮
4. 搜索只作用于**当前选中的库**；LRCLIB / Netease 用服务商搜索，Local 本地模糊匹配
5. 打开窗口仍自动搜索当前歌曲（预填曲名）

不在本期范围：
- 不做实时防抖搜索（点按钮/回车才触发）
- 不做跨库合并搜索（保留库下拉框单选）
- 不改 Lyricify / 播放主歌词流（那是 `LyricsService` 的兜底链职责）
- 不迁移配置、不动 appsettings.json

## 当前相关代码（事实基线）

- `src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml(.cs)` — 版本选择窗口
  - 顶部 `库下拉框 + 当前曲目 TextBlock`
  - `RebindForTrack` 在每次开窗/切歌时同步曲目并重搜
  - 底部有"刷新 / 应用所选版本 / 关闭"按钮
  - 关闭逻辑：单例 `Hide()`，`OnClosingWindow` `e.Cancel = true; Hide()`
- `src/ABLyrics.App/Services/Lyrics/ILyricsSearchService.cs` — 聚合层接口
  - `SearchAsync(TrackInfo track, string library, CancellationToken)`
- `src/ABLyrics.App/Services/Lyrics/LyricsSearchService.cs` — 实现
  - `SearchLrclibAsync`：`LrcLibClient.SearchAsync(track.Name, track.Artist, track.Album)`
  - `SearchNeteaseAsync`：`keyword = $"{track.Artist} {track.Name}"` → `SearchNew(keyword)`
  - Local：`LocalLyricsSearchProvider.Search(track)`
- `src/ABLyrics.App/Services/Lyrics/LrcLibClient.cs`
  - `SearchAsync(trackName, artistName, albumName)` 构造 `q=` 后 `/api/search?q=`
  - `BuildSearchQuery` / `TrackNameKey` 做关键词规范化与过滤
- `src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs` — 本地文件名/内容匹配
- `src/ABLyrics.App/Models/LyricsCandidate.cs` — 统一候选 + `CandidateOrigin`
- WPF-UI **3.1.1**（`FluentWindow`）

## 设计

### 1. 窗口锁定语义（核心行为变更）

- **打开窗口时**：`RebindForTrack` / `OnLoad` 用**当前播放曲目**初始化——记录该曲目的 Id/Artist/Name/Album，写入标题栏，预填搜索框=曲名，并按该曲目元数据自动搜一次。
- **之后锁定期**：窗口不再响应播放器切歌。移除"用户切歌 → `_currentTrack` 变化 → 自动重绑/重搜"的行为。（新增的"当前播放已切换"提示也给掉——本设计保持简单：完全锁定，用户想搜新歌就关掉重开。）
- 保留：用户在当前窗口内改搜索词 + 点搜索 → 手动搜索；切库 → 按当前选中库重新搜索（用搜索框当前词，若未填则用锁定曲名）。

> 设计取舍（A）：窗口完全锁定打开时的歌，不做"换到当前播放歌曲"按钮。降低复杂度，符合"想搜新歌就重开"的直觉。

### 2. 标题栏改造

- `Title` 动态设为 `选择歌词版本 — {歌手}《{歌名}》({专辑})`（专辑为空则省略）。
- **窗口控制按钮**：只显示 **最小化 + 关闭**，去掉最大化。
  - 实现：用 WPF-UI `FluentWindow`，自定义标题栏控制按钮（`WindowStyle="None"` + 自绘按钮，或利用 WPF-UI 的标题栏覆盖机制），放置最小化/关闭两个按钮。
  - 最小化按钮 → `WindowState = Minimized`；关闭按钮 → 现有的 `Hide()`（单例回收），保持 `OnClosingWindow` 拦截逻辑。
- 移除顶部原"当前曲目：…"TextBlock。

### 3. 搜索栏布局

内容区顶部（库 + 搜索一行）：
```
库: [LRCLIB ▼]   搜索: [______________________]  [搜索]
```
- 搜索框 `TextBox`（初始值=锁定曲名，可编辑）
- 搜索按钮"搜索"，回车（`KeyDown` → Enter）同样触发
- 切换库下拉框 → 用**搜索框当前词**（未填则锁定曲名）重新搜索该库
- 去掉底部"刷新"按钮

搜索触发规则（确认：方案 A，点按钮/回车才搜，不做实时防抖）。

### 4. 搜索服务层：新增关键词搜索

给 `ILyricsSearchService` 新增方法，不动现有 `SearchAsync`：

```csharp
Task<IReadOnlyList<LyricsCandidate>> SearchByKeywordAsync(
    string keyword,
    string library,
    CancellationToken cancellationToken = default);
```

`LyricsSearchService` 实现：
- `LRCLIB`：`LrcLibClient.SearchByKeywordAsync(keyword, ct)` —— 新增入口把 keyword 直接作为 `q=` 关键词搜索，返回命中的候选（沿用现有的"只展示 synced + duration 排序 + Label 构造"逻辑）。
- `Netease`：`SearchNew(keyword)`（替换原 `{artist} {name}` 拼接），沿用现有单候选逻辑。
- `Local`：`LocalLyricsSearchProvider` 新增按**关键词**做文件名/内容模糊匹配的方法。
- 未知库 → 空数组（与现状一致）。

**现有 `SearchAsync(track, library)` 保留**，供窗口打开时的自动搜索使用（内部最终也复用上述关键词搜索能力，传入 track 元数据拼出的关键词，或不强求——保持两入口独立亦可，按实现时最小改动决定）。

### 5. LrcLibClient 改动

新增关键词搜索入口，复用现有 `/api/search?q=` 与 `TrackNameKey` 过滤/排序逻辑：
```csharp
public Task<IReadOnlyList<LrcLibSearchHit>> SearchByKeywordAsync(
    string keyword, CancellationToken ct = default);
```
关键词为空 → 返回空列表。保留现有 `SearchAsync(trackName, artistName, albumName)` 兼容旧调用。

### 6. UI 线程 / 错误处理

- 搜索在后台线程完成，UI 线程更新（沿用现有 `ConfigureAwait(true)` 模式）。
- 搜索失败 → `StatusText` 显示"搜索失败"，候选列表清空；异常经 `DevExceptionReporter` 暴露（与现状一致）。

## 测试

### `tests/ABLyrics.App.Tests/LrcLibClientSearchTests.cs`（扩展）
- `SearchByKeyword_EmptyKeyword_ReturnsEmpty`
- `SearchByKeyword_NonEmpty_ParsesArray`（含带 q 的请求断言）
- `SearchByKeyword_Non2xx_ReturnsEmpty`
- `SearchByKeyword_NetworkError_ReturnsEmpty`

### `tests/ABLyrics.App.Tests/LocalLyricsSearchProviderTests.cs`（扩展，若新增本地关键词方法）
- `SearchByKeyword_MatchesFileName`
- `SearchByKeyword_MatchesContent`
- `SearchByKeyword_NoMatch_ReturnsEmpty`

### `tests/ABLyrics.App.Tests/LyricsSearchServiceTests.cs`（扩展）
- `SearchByKeyword_Lrclib_CallsLrcClientKeyword`
- `SearchByKeyword_Netease_CallsSearchNew`
- `SearchByKeyword_Local_CallsLocalProvider`
- `SearchByKeyword_UnknownLibrary_ReturnsEmpty`

### 构建
- `dotnet build ABLyrics.sln` 零警告（基线零警告）

## 代码组织（最终文件清单）

**修改**：
- `src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml` — 标题栏控制按钮、搜索栏、移除当前曲目行、移除刷新按钮
- `src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml.cs` — 锁定歌曲语义、标题栏设置、搜索/回车触发、RebindForTrack 调整
- `src/ABLyrics.App/Services/Lyrics/ILyricsSearchService.cs` — 加 `SearchByKeywordAsync`
- `src/ABLyrics.App/Services/Lyrics/LyricsSearchService.cs` — 实现关键词搜索分支
- `src/ABLyrics.App/Services/Lyrics/LrcLibClient.cs` — 加 `SearchByKeywordAsync`
- `src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs` — 加本地关键词模糊匹配
- `tests/ABLyrics.App.Tests/LrcLibClientSearchTests.cs`
- `tests/ABLyrics.App.Tests/LocalLyricsSearchProviderTests.cs`
- `tests/ABLyrics.App.Tests/LyricsSearchServiceTests.cs`

## 验收清单

1. `dotnet test ABLyrics.sln` 全绿
2. `dotnet build ABLyrics.sln` 零警告
3. 手动场景：
   - 播放《晴天》→ 打开选版本窗口 → 标题栏显示「选择歌词版本 — 周杰伦《晴天》(七里香)」，自动搜出 LRCLIB 候选
   - 播放器切到其它歌 → 窗口内容不变（仍锁定《晴天》）
   - 改搜索框为"我們好好的" → 点搜索 → LRCLIB 按关键词重搜
   - 切库到 Netease → 用同一关键词搜 Netease
   - 切库到 Local → 关键词做本地模糊匹配
   - 标题栏只有最小化 + 关闭按钮；关闭窗口 → 单例 Hide，进程退出才真正关闭
   - 窗口打开状态下再次打开 → 不重复触发搜索（沿用单例）
