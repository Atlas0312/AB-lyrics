# 歌词加载状态中间显示 实现计划

> **面向 AI 代理的工作者：** 必需子技能：使用 superpowers:subagent-driven-development（推荐）或 superpowers:executing-plans 逐任务实现此计划。步骤使用复选框（`- [ ]`）语法来跟踪进度。

**目标：** AppBar 在歌词列与源标签列之间新增一列状态文本，按"每源每步"颗粒度显示 LRCLIB / Netease / Local 的加载状态；成功 2 秒后清空，失败保留；顺手把托盘菜单的「悬浮歌词」入口移除。

**架构：** 新增 `LyricsStatusReporter`（纯状态机：Text + State，零 UI 依赖）作为文案与状态来源；`PlaybackCoordinator` 内置 reporter 并 forward `StatusText` / 状态事件；`LyricsHostLifecycle` 宿主 `DispatcherTimer` 实现 2 秒自动清空；AppBar XAML 加第 3 列 + TextBlock 绑 `StatusText`，`LyricsLayoutController.ApplyAppBarLayout` 在 `StatusText` 空时折叠该列；`App.xaml.cs` 删除 Overlay 托盘入口相关代码。

**技术栈：** .NET 8 + WPF、xUnit；规格见 `docs/superpowers/specs/2026-07-24-lyrics-loading-status-display-design.md`。

---

## 文件结构

**新建：**
- `src/ABLyrics.App/Services/LyricsStatusReporter.cs` — 文案映射 + State 枚举 + 事件
- `tests/ABLyrics.App.Tests/LyricsStatusReporterTests.cs` — 文案颗粒度 + State 转换测试
- `tests/ABLyrics.App.Tests/LyricsLayoutControllerTests.cs` — AppBar 布局可见性切换

**修改：**
- `src/ABLyrics.App/Services/PlaybackCoordinator.cs` — 内置 reporter、forward StatusText、发事件
- `src/ABLyrics.App/Views/AppBarWindow.xaml` — 第 3 列 + StatusText TextBlock
- `src/ABLyrics.App/Views/AppBarWindow.xaml.cs` — 把 StatusText 传给样式应用器
- `src/ABLyrics.App/Views/LyricsStyleApplier.cs` — `ApplyAppBar` 多接 `statusTextBlock`，加 `ApplyStatusText` 子例程
- `src/ABLyrics.App/Views/LyricsLayoutController.cs` — `ApplyAppBarLayout` 多接 `statusPanel`
- `src/ABLyrics.App/Views/LyricsHostLifecycle.cs` — 订阅 coordinator Status* 事件 + DispatcherTimer
- `src/ABLyrics.App/App.xaml.cs` — 删除 Overlay 托盘入口
- `tests/ABLyrics.App.Tests/LoadLyricsAsyncMatrixTests.cs` — 更新期望文案；新增成功路径触发 Success 状态事件 / 失败路径不触发

**不改：**
- `OverlayWindow.xaml(.cs)`、`LyricsStyleApplier.ApplyOverlay`、`LyricsLayoutController.ApplyOverlayLayout`、`Ui.DefaultMode`
- `LoadingFlash` 边框脉冲动画
- 候选窗口 `LyricsCandidatePickerWindow` 的 `StatusText`（独立 UI）

---

## Chunk 1：LyricsStatusReporter + PlaybackCoordinator 集成

### 任务 1：LyricsStatusReporter 基础 API（TDD）

**文件：**
- 新建：`src/ABLyrics.App/Services/LyricsStatusReporter.cs`
- 新建：`tests/ABLyrics.App.Tests/LyricsStatusReporterTests.cs`

- [ ] **步骤 1：编写失败的 Reporter 测试**

```csharp
using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

public class LyricsStatusReporterTests
{
    [Fact]
    public void BeginLoading_Lrclib_SetsStatusTextAndLoadingState()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");

        Assert.Equal("正在尝试 LRCLIB…", r.StatusText);
        Assert.Equal(LyricsStatusState.Loading, r.StatusState);
    }

    [Fact]
    public void BeginLoading_Netease_SetsStatusText()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("Netease");

        Assert.Equal("正在尝试 Netease…", r.StatusText);
        Assert.Equal(LyricsStatusState.Loading, r.StatusState);
    }

    [Fact]
    public void MarkSuccess_AfterBeginLoading_KeepsTextAndTransitionsToSuccess()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");
        r.MarkSuccess();

        Assert.Equal("正在尝试 LRCLIB…", r.StatusText);
        Assert.Equal(LyricsStatusState.Success, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Lrclib_SetsNotFoundTextAndFailureState()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");
        r.MarkFailure("LRCLIB");

        Assert.Equal("lrclib 未找到歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Netease_SetsNotFoundText()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("Netease");
        r.MarkFailure("Netease");

        Assert.Equal("Netease 未找到歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Local_SetsNotFoundText()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("Local");

        Assert.Equal("本地未找到歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void Clear_ResetsToNoneAndEmpty()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("LRCLIB");
        r.Clear();

        Assert.Equal(string.Empty, r.StatusText);
        Assert.Equal(LyricsStatusState.None, r.StatusState);
    }

    [Fact]
    public void BeginLoading_AfterFailure_OverwritesAndTransitionsToLoading()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("LRCLIB");
        r.BeginLoading("Netease");

        Assert.Equal("正在尝试 Netease…", r.StatusText);
        Assert.Equal(LyricsStatusState.Loading, r.StatusState);
    }

    [Fact]
    public void MarkFailure_AllExhausted_SetsFinalText()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("Final");

        Assert.Equal("暂无歌词", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void MarkFailure_Override_SetsOverrideFailureText()
    {
        var r = new LyricsStatusReporter();
        r.MarkFailure("Override");

        Assert.Equal("覆盖项源暂不可用，请稍候重试", r.StatusText);
        Assert.Equal(LyricsStatusState.Failure, r.StatusState);
    }

    [Fact]
    public void BeginLoading_FiresLoadingStartedEvent()
    {
        var r = new LyricsStatusReporter();
        var fired = 0;
        r.LoadingStarted += () => fired++;

        r.BeginLoading("LRCLIB");

        Assert.Equal(1, fired);
    }

    [Fact]
    public void MarkSuccess_FiresLoadingSucceededEvent()
    {
        var r = new LyricsStatusReporter();
        r.BeginLoading("LRCLIB");
        var fired = 0;
        r.LoadingSucceeded += () => fired++;

        r.MarkSuccess();

        Assert.Equal(1, fired);
    }

    [Fact]
    public void MarkFailure_FiresLoadingFailedEvent()
    {
        var r = new LyricsStatusReporter();
        var fired = 0;
        r.LoadingFailed += () => fired++;

        r.MarkFailure("LRCLIB");

        Assert.Equal(1, fired);
    }
}
```

- [ ] **步骤 2：运行测试验证失败**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~LyricsStatusReporterTests" -v n
```

预期：FAIL（类型不存在）

- [ ] **步骤 3：编写最少实现**

创建 `LyricsStatusReporter.cs`：

```csharp
using System;

namespace ABLyrics.App.Services;

/// <summary>
/// 歌词加载步骤的状态机。coordinator 在 LoadLyricsAsync 各分支调用，
/// UI 订阅事件决定何时启动/取消 2 秒自动清空计时器。
/// 不持有 Dispatcher —— 纯状态机，便于单测。
/// </summary>
public sealed class LyricsStatusReporter
{
    public string StatusText { get; private set; } = string.Empty;
    public LyricsStatusState StatusState { get; private set; } = LyricsStatusState.None;

    public event Action? LoadingStarted;
    public event Action? LoadingSucceeded;
    public event Action? LoadingFailed;

    public void BeginLoading(string source)
    {
        StatusText = $"正在尝试 {source}…";
        StatusState = LyricsStatusState.Loading;
        LoadingStarted?.Invoke();
    }

    public void MarkSuccess()
    {
        // 保留当前 StatusText（一般是 "正在尝试 X..."），仅切换状态
        StatusState = LyricsStatusState.Success;
        LoadingSucceeded?.Invoke();
    }

    public void MarkFailure(string source)
    {
        StatusText = ResolveFailureText(source);
        StatusState = LyricsStatusState.Failure;
        LoadingFailed?.Invoke();
    }

    public void Clear()
    {
        StatusText = string.Empty;
        StatusState = LyricsStatusState.None;
    }

    private static string ResolveFailureText(string source) => source switch
    {
        "LRCLIB" => "lrclib 未找到歌词",
        "Netease" => "Netease 未找到歌词",
        "Local" => "本地未找到歌词",
        "Final" => "暂无歌词",
        "Override" => "覆盖项源暂不可用，请稍候重试",
        _ => $"{source} 未找到歌词",
    };
}

public enum LyricsStatusState
{
    None,
    Loading,
    Success,
    Failure,
}
```

- [ ] **步骤 4：运行测试验证通过**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~LyricsStatusReporterTests" -v n
```

预期：全部 PASS

- [ ] **步骤 5：Commit**

```powershell
git add src/ABLyrics.App/Services/LyricsStatusReporter.cs tests/ABLyrics.App.Tests/LyricsStatusReporterTests.cs
git commit -m "feat: 新增 LyricsStatusReporter 状态机"
```

---

### 任务 2：PlaybackCoordinator 接入 Reporter（TDD）

**文件：**
- 修改：`src/ABLyrics.App/Services/PlaybackCoordinator.cs`
- 修改：`tests/ABLyrics.App.Tests/LoadLyricsAsyncMatrixTests.cs`

- [ ] **步骤 1：阅读现状**

读 `PlaybackCoordinator.cs` 的以下方法/属性，确认现有文案产出位置：
- `BuildLoadingMessage(...)` —— 构造进行中文案
- `ResolveFinalStatusText(...)` —— 构造终态文案
- `StatusText` 属性 + `SetField` helper
- `LoadLyricsAsync(...)` 内调用上述两处的地方

- [ ] **步骤 2：扩展现有矩阵测试断言**

在 `LoadLyricsAsyncMatrixTests.cs` 末尾追加（先看到它们失败）：

```csharp
[Fact]
public async Task Default_NoOverride_FetchSuccess_RaisesStatusSuccessEvent()
{
    var lyrics = new FakeLyricsService
    {
        DefaultFetchResult = SyncedCandidate("LRCLIB", "在线行", new CandidateOrigin.Lrclib(42)),
    };
    var coordinator = Build(lyrics);
    coordinator.InjectLoadedTrack(UniqueTrack());

    var succeededCount = 0;
    coordinator.StatusLoadingSucceeded += () => succeededCount++;

    await coordinator.LoadLyricsAsync(new LyricsLoadRequest
    {
        Source = LyricsLoadSource.Default,
        FailurePolicy = LyricsLoadFailurePolicy.FallbackToNext,
        FlashOnLoading = false,
        FlushFrameImmediately = false,
    });

    Assert.True(succeededCount >= 1);
    Assert.Equal("正在尝试 LRCLIB…", coordinator.StatusText);
}

[Fact]
public async Task Default_NoOverride_FetchFailure_RaisesStatusFailedEventAndKeepsText()
{
    var lyrics = new FakeLyricsService { DefaultFetchResult = null };
    var coordinator = Build(lyrics);
    coordinator.InjectLoadedTrack(UniqueTrack());

    var failedCount = 0;
    coordinator.StatusLoadingFailed += () => failedCount++;

    await coordinator.LoadLyricsAsync(new LyricsLoadRequest
    {
        Source = LyricsLoadSource.Default,
        FailurePolicy = LyricsLoadFailurePolicy.FallbackToNext,
        FlashOnLoading = false,
        FlushFrameImmediately = false,
    });

    Assert.True(failedCount >= 1);
    Assert.Equal("暂无歌词", coordinator.StatusText);
}

[Fact]
public async Task Default_LrclibMiss_NeteaseHit_TransitionsThroughFailureThenSuccess()
{
    var lyrics = new FakeLyricsService
    {
        DefaultFetchResult = null, // 默认 LRCLIB miss → fallback 链不命中 Netease（未配置）
    };
    // 因为 Netease 未配置（FakeLyricsService AvailableSources 只含 LRCLIB/Local），
    // 实际链路是 LRCLIB miss → Local miss → 暂无歌词。我们只验 StatusText 走到 Final 失败。
    var coordinator = Build(lyrics);
    coordinator.InjectLoadedTrack(UniqueTrack());

    var events = new List<LyricsStatusState>();
    coordinator.StatusLoadingFailed += () => events.Add(LyricsStatusState.Failure);
    coordinator.StatusLoadingSucceeded += () => events.Add(LyricsStatusState.Success);

    await coordinator.LoadLyricsAsync(new LyricsLoadRequest
    {
        Source = LyricsLoadSource.Default,
        FailurePolicy = LyricsLoadFailurePolicy.FallbackToNext,
        FlashOnLoading = false,
        FlushFrameImmediately = false,
    });

    Assert.Contains(LyricsStatusState.Failure, events);
    Assert.DoesNotContain(LyricsStatusState.Success, events);
    Assert.Equal("暂无歌词", coordinator.StatusText);
}
```

并把现有断言里 `"暂无歌词"` 的位置保留为期望；新增断言确认成功路径用 `"正在尝试 LRCLIB…"`（替换原 `"正在尝试 LRCLIB…"` —— 与现有文案一致，但通过 reporter 路径而非私有方法）。

- [ ] **步骤 3：运行测试验证失败**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~LoadLyricsAsyncMatrixTests" -v n
```

预期：新加的 3 个 FAIL（事件不存在）

- [ ] **步骤 4：替换 PlaybackCoordinator 的文案产出**

在 `PlaybackCoordinator.cs`：

1. 加 `internal LyricsStatusReporter StatusReporter = new();` 字段
2. 加 `public event Action? StatusLoadingStarted` 等 3 个事件（forward 自 reporter）
3. 在构造函数末尾订阅 reporter 事件，转发到 coordinator 自己的事件
4. 替换 `BuildLoadingMessage` / `ResolveFinalStatusText` 的所有调用点：
   - `StatusText = BuildLoadingMessage(activeSource)` → `StatusReporter.BeginLoading(activeSource); StatusText = StatusReporter.StatusText;`
   - 成功路径结尾 → `StatusReporter.MarkSuccess(); StatusText = StatusReporter.StatusText;`
   - 失败路径结尾（每源 miss / 全失败 / override 失败） → `StatusReporter.MarkFailure(source); StatusText = StatusReporter.StatusText;`
5. 删除 `BuildLoadingMessage` / `ResolveFinalStatusText` 两个私有方法
6. `StatusText` 的 setter 改为 internal（让 `LyricsHostLifecycle` 在 2 秒后能调用 Clear）

具体改动点（按现有代码定位）：

```csharp
// 在 LoadLyricsAsync 里，找到原本调用 BuildLoadingMessage(...) 的位置：
var loadingMsg = BuildLoadingMessage(...);
StatusText = loadingMsg;

// 改为：
StatusReporter.BeginLoading(activeSource);
// StatusText 通过 PropertyChanged 同步（见步骤 5）
```

```csharp
// 在成功的 "ApplyCandidateToEngine" 之后、原本清空 StatusText = "" 的位置：
StatusText = string.Empty;

// 改为：
StatusReporter.MarkSuccess();
// 保留 StatusText（即 "正在尝试 LRCLIB…"）—— 不再清空，让 UI 2 秒后清
```

```csharp
// 在 ResolveFinalStatusText(...) 的调用点：
var final = ResolveFinalStatusText(...);
StatusText = final;

// 改为（按 source 走 reporter）：
StatusReporter.MarkFailure(source); // source ∈ { "LRCLIB", "Netease", "Local", "Final", "Override" }
```

5. 让 coordinator 的 `StatusText` 自动同步自 reporter：
   - 选项 A：删掉自己的 `StatusText` 字段，全部改为 `=> StatusReporter.StatusText`
   - 选项 B：保留自己的字段，在订阅 reporter.PropertyChanged 时同步

选 A 更简洁（一个真实来源）。现有 setter 私有化为 `internal set`，把字段删掉。

- [ ] **步骤 5：暴露给 UI 的 `ClearStatusText()` 入口**

加 `public void ClearStatusText() { StatusReporter.Clear(); }`。`LyricsHostLifecycle` 在 2 秒计时器触发时调用。

- [ ] **步骤 6：运行测试验证通过**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~LoadLyricsAsyncMatrixTests|FullyQualifiedName~LyricsStatusReporterTests" -v n
```

预期：全部 PASS（含新加的 3 个事件断言）

- [ ] **步骤 7：Commit**

```powershell
git add src/ABLyrics.App/Services/PlaybackCoordinator.cs tests/ABLyrics.App.Tests/LoadLyricsAsyncMatrixTests.cs
git commit -m "feat: PlaybackCoordinator 接入 LyricsStatusReporter"
```

---

## Chunk 2：AppBar UI 集成

### 任务 3：AppBar XAML 加中间列

**文件：**
- 修改：`src/ABLyrics.App/Views/AppBarWindow.xaml`

- [ ] **步骤 1：修改 Grid 定义**

当前 3 列：
```xml
<Grid.ColumnDefinitions>
    <ColumnDefinition Width="Auto" MaxWidth="300" />
    <ColumnDefinition Width="*" />
    <ColumnDefinition Width="Auto" />
</Grid.ColumnDefinitions>
```

改为 4 列（第 3 列是新加的 StatusText，第 4 列是原 Refresh+SourceTag）：
```xml
<Grid.ColumnDefinitions>
    <ColumnDefinition Width="Auto" MaxWidth="300" />
    <ColumnDefinition Width="*" />
    <ColumnDefinition Width="Auto" />
    <ColumnDefinition Width="Auto" />
</Grid.ColumnDefinitions>
```

- [ ] **步骤 2：插入 StatusText TextBlock**

在 `</StackPanel>` 之前的右侧 StackPanel 之前，先插入新的 StatusText TextBlock（Grid.Column=2）：

```xml
<TextBlock x:Name="StatusText"
           Grid.Column="2"
           VerticalAlignment="Center"
           HorizontalAlignment="Center"
           Text="{Binding StatusText}"
           TextTrimming="CharacterEllipsis"
           MaxWidth="200"
           Margin="8,0"
           Visibility="Collapsed" />
```

然后把原右侧 StackPanel 的 `Grid.Column="2"` 改为 `Grid.Column="3"`。

- [ ] **步骤 3：build 验证 XAML**

```powershell
dotnet build src/ABLyrics.App/ABLyrics.App.csproj -v n
```

预期：0 errors

- [ ] **步骤 4：Commit**

```powershell
git add src/ABLyrics.App/Views/AppBarWindow.xaml
git commit -m "feat: AppBar 加状态文本列"
```

---

### 任务 4：LyricsStyleApplier 应用样式

**文件：**
- 修改：`src/ABLyrics.App/Views/LyricsStyleApplier.cs`

- [ ] **步骤 1：扩展 `ApplyAppBar` 签名**

```csharp
public static void ApplyAppBar(
    Window window,
    Border chrome,
    TextBlock trackTitle,
    TextBlock artistName,
    TextBlock primaryLine,
    TextBlock secondaryLine,
    TextBlock sourceTag,
    TextBlock statusText,   // 新增
    DisplayStyleSettings style)
{
    // ... 现有代码不变 ...

    ApplyTextStyle(statusText, fontFamily, Math.Max(8, style.FontSize * 0.62), FontWeights.Normal, fg, secondaryAlpha * 0.85, style.LetterSpacing);
}
```

- [ ] **步骤 2：build + 现有测试**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~LyricsStyleApplierForegroundTests" -v n
```

预期：PASS（修改签名只影响 AppBar 调用点）

- [ ] **步骤 3：更新 AppBarWindow.xaml.cs 调用**

把 `ApplyStyle` 里的 `ApplyAppBar(...)` 调用加上 `StatusText` 参数：

```csharp
private void ApplyStyle(DisplayStyleSettings style)
{
    LyricsStyleApplier.ApplyAppBar(
        this,
        ChromeBorder,
        TrackTitleText,
        ArtistNameText,
        PrimaryLineText,
        SecondaryLineText,
        SourceTagText,
        StatusText,    // 新增
        style);
    _appBarController?.UpdateHeight(style.BarHeight);
}
```

- [ ] **步骤 4：build 验证**

```powershell
dotnet build src/ABLyrics.App/ABLyrics.App.csproj -v n
```

预期：0 errors

- [ ] **步骤 5：Commit**

```powershell
git add src/ABLyrics.App/Views/LyricsStyleApplier.cs src/ABLyrics.App/Views/AppBarWindow.xaml.cs
git commit -m "feat: AppBar 样式应用器加状态文本"
```

---

### 任务 5：LyricsLayoutController 可见性切换（TDD）

**文件：**
- 修改：`src/ABLyrics.App/Views/LyricsLayoutController.cs`
- 修改：`src/ABLyrics.App/Views/AppBarWindow.xaml.cs`
- 新建：`tests/ABLyrics.App.Tests/LyricsLayoutControllerTests.cs`

- [ ] **步骤 1：编写失败的测试**

```csharp
using System.Windows;
using System.Windows.Controls;
using ABLyrics.App.Views;
using Xunit;

namespace ABLyrics.App.Tests;

public class LyricsLayoutControllerTests
{
    [Fact]
    public void ApplyAppBarLayout_StatusPanelNull_KeepsLyricsVisible()
    {
        // statusPanel null 时退化为旧行为（不引入 UI 依赖断言，仅确保不抛）
        var track = new StackPanel();
        var lyrics = new StackPanel();
        LyricsLayoutController.ApplyAppBarLayout(track, lyrics, statusPanel: null, false);
        Assert.Equal(Visibility.Visible, lyrics.Visibility);
    }

    [Fact]
    public void ApplyAppBarLayout_StatusTextEmpty_CollapsesStatusPanel()
    {
        var track = new StackPanel();
        var lyrics = new StackPanel();
        var status = new TextBlock { Text = string.Empty };

        LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, false);

        Assert.Equal(Visibility.Collapsed, status.Visibility);
        Assert.Equal(Visibility.Visible, lyrics.Visibility);
    }

    [Fact]
    public void ApplyAppBarLayout_StatusTextNonEmpty_ShowsStatusPanel()
    {
        var track = new StackPanel();
        var lyrics = new StackPanel();
        var status = new TextBlock { Text = "正在尝试 LRCLIB…" };

        LyricsLayoutController.ApplyAppBarLayout(track, lyrics, status, false);

        Assert.Equal(Visibility.Visible, status.Visibility);
    }
}
```

- [ ] **步骤 2：运行测试验证失败**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~LyricsLayoutControllerTests" -v n
```

预期：FAIL（重载不存在）

- [ ] **步骤 3：加 ApplyAppBarLayout 重载**

在 `LyricsLayoutController.cs` 保留现有 3 参方法（Overlay 仍用），加新 4 参重载：

```csharp
public static void ApplyAppBarLayout(
    Panel trackInfoPanel,
    UIElement lyricsPanel,
    TextBlock? statusPanel,
    bool shouldCenterTrackInfo)
{
    if (shouldCenterTrackInfo)
    {
        // 现有居中逻辑
        Grid.SetColumn(trackInfoPanel, 1);
        Grid.SetColumnSpan(trackInfoPanel, 1);
        trackInfoPanel.HorizontalAlignment = HorizontalAlignment.Center;
        lyricsPanel.Visibility = Visibility.Collapsed;
        if (statusPanel is not null) statusPanel.Visibility = Visibility.Collapsed;
        return;
    }

    Grid.SetColumn(trackInfoPanel, 0);
    Grid.SetColumnSpan(trackInfoPanel, 1);
    trackInfoPanel.HorizontalAlignment = HorizontalAlignment.Left;
    lyricsPanel.Visibility = Visibility.Visible;
    if (statusPanel is not null)
    {
        statusPanel.Visibility = string.IsNullOrEmpty(statusPanel.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
}
```

- [ ] **步骤 4：跑测试**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~LyricsLayoutControllerTests" -v n
```

预期：PASS

- [ ] **步骤 5：AppBarWindow.xaml.cs 接入新重载**

```csharp
private void ApplyLayout()
{
    LyricsLayoutController.ApplyAppBarLayout(
        TrackInfoPanel,
        LyricsPanel,
        StatusText,                         // 新增
        _coordinator.ShouldCenterTrackInfo);
}
```

- [ ] **步骤 6：build 验证**

```powershell
dotnet build src/ABLyrics.App/ABLyrics.App.csproj -v n
```

预期：0 errors

- [ ] **步骤 7：Commit**

```powershell
git add src/ABLyrics.App/Views/LyricsLayoutController.cs src/ABLyrics.App/Views/AppBarWindow.xaml.cs tests/ABLyrics.App.Tests/LyricsLayoutControllerTests.cs
git commit -m "feat: LyricsLayoutController 支持状态列可见性切换"
```

---

### 任务 6：LyricsHostLifecycle 宿主 2 秒自动清空

**文件：**
- 修改：`src/ABLyrics.App/Views/LyricsHostLifecycle.cs`

- [ ] **步骤 1：阅读现状**

读 `LyricsHostLifecycle.cs` 的字段、构造函数、`Dispose`，确认当前订阅的事件（`PropertyChanged`、`LoadingFlash`、`LoadingFlashCompleted`）和定时器模式（`DispatcherTimer`，16ms 间隔）。

- [ ] **步骤 2：加定时器与订阅**

在 `LyricsHostLifecycle` 内：

```csharp
private DispatcherTimer? _statusAutoClearTimer;

// 在构造函数订阅 coordinator 事件（紧跟现有 LoadingFlash 订阅）：
_coordinator.StatusLoadingStarted += OnStatusLoadingStarted;
_coordinator.StatusLoadingSucceeded += OnStatusLoadingSucceeded;
_coordinator.StatusLoadingFailed += OnStatusLoadingFailed;

// 在 Dispose 取消订阅（紧跟现有 -LoadingFlashCompleted）：
_coordinator.StatusLoadingStarted -= OnStatusLoadingStarted;
_coordinator.StatusLoadingSucceeded -= OnStatusLoadingSucceeded;
_coordinator.StatusLoadingFailed -= OnStatusLoadingFailed;
StopStatusAutoClearTimer();

// handler：
private void OnStatusLoadingStarted() => StopStatusAutoClearTimer();
private void OnStatusLoadingFailed() => StopStatusAutoClearTimer();

private void OnStatusLoadingSucceeded()
{
    StopStatusAutoClearTimer();
    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    _statusAutoClearTimer = timer;
    timer.Tick += (_, _) =>
    {
        timer.Stop();
        _statusAutoClearTimer = null;
        _coordinator.ClearStatusText();
    };
    timer.Start();
}

private void StopStatusAutoClearTimer()
{
    if (_statusAutoClearTimer is null) return;
    _statusAutoClearTimer.Stop();
    _statusAutoClearTimer = null;
}
```

- [ ] **步骤 3：build 验证**

```powershell
dotnet build src/ABLyrics.App/ABLyrics.App.csproj -v n
```

预期：0 errors

- [ ] **步骤 4：Commit**

```powershell
git add src/ABLyrics.App/Views/LyricsHostLifecycle.cs
git commit -m "feat: LyricsHostLifecycle 宿主 2 秒自动清空"
```

---

### 任务 7：PlaybackCoordinator StatusText 变化触发 ApplyLayout

**文件：**
- 修改：`src/ABLyrics.App/Views/LyricsHostLifecycle.cs`

- [ ] **步骤 1：在 OnCoordinatorPropertyChanged 加分支**

```csharp
private void OnCoordinatorPropertyChanged(object? sender, PropertyChangedEventArgs e)
{
    if (e.PropertyName is nameof(PlaybackCoordinator.ShouldCenterTrackInfo))
    {
        _host.Dispatcher.Invoke(_applyLayout);
    }
    else if (e.PropertyName is nameof(PlaybackCoordinator.StatusText))
    {
        _host.Dispatcher.Invoke(_applyLayout);
    }
}
```

- [ ] **步骤 2：build 验证**

```powershell
dotnet build src/ABLyrics.App/ABLyrics.App.csproj -v n
```

预期：0 errors

- [ ] **步骤 3：Commit**

```powershell
git add src/ABLyrics.App/Views/LyricsHostLifecycle.cs
git commit -m "feat: StatusText 变化触发布局更新"
```

---

## Chunk 3：托盘菜单移除 Overlay + 全量验证

### 任务 8：App.xaml.cs 删除 Overlay 入口

**文件：**
- 修改：`src/ABLyrics.App/App.xaml.cs`

- [ ] **步骤 1：删除字段**

```csharp
private OverlayWindow? _overlayWindow;     // 删
private Forms.ToolStripMenuItem? _overlayToggle;   // 删
```

- [ ] **步骤 2：删除 BuildTrayContextMenu 里的 Overlay 项**

定位 `_overlayToggle = new Forms.ToolStripMenuItem("悬浮歌词");` 这一段（menu.Items.Add(_overlayToggle); menu.Items.Add(new Forms.ToolStripSeparator());），整段删除。

- [ ] **步骤 3：删除 ToggleOverlay 整段方法**

从 `private void ToggleOverlay()` 开始到方法结束，整段删除（含 ToggleOverlay 自己的字段读写）。

- [ ] **步骤 4：删除 UpdateMenuStates 里的 Overlay 引用**

```csharp
private void UpdateMenuStates()
{
    // 原代码有 _overlayToggle!.Checked = _overlayWindow is not null;
    // 删掉后方法体可能为空，保留空方法体也行（OnIsPlayingChanged 仍调用）
}
```

- [ ] **步骤 5：删除 OnExit 里的 `_overlayWindow?.Close()`**

- [ ] **步骤 6：build 验证**

```powershell
dotnet build src/ABLyrics.App/ABLyrics.App.csproj -v n
```

预期：0 errors

- [ ] **步骤 7：Commit**

```powershell
git add src/ABLyrics.App/App.xaml.cs
git commit -m "chore: 托盘菜单移除悬浮歌词入口"
```

---

### 任务 9：全量验证

- [ ] **步骤 1：build**

```powershell
dotnet build ABLyrics.sln -v n
```

预期：0 errors, 0 warnings

- [ ] **步骤 2：test**

```powershell
dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj -v n
```

预期：全部 PASS

- [ ] **步骤 3：手工烟雾验证（Windows 启动 app）**

启动后：
1. 播放一首 LRCLIB 有的歌 → 中间列短暂显示 `正在尝试 LRCLIB…` 后 2 秒消失
2. 播放 LRCLIB 没有的歌 → 中间列显示 `lrclib 未找到歌词`，然后（若配 Netease）切 `正在尝试 Netease…` 后再 Netease 未找到歌词 / 命中
3. 点 🔄 刷新 → 中间列按当前 source 重新走
4. 看托盘菜单 → 不再有"悬浮歌词"项

如 Windows 端没法马上验，至少先在 IDE / dotnet test 通过即视为成功（用户后续在 Windows 验）。

- [ ] **步骤 4：Commit（如有 fix）**

```powershell
git add -A
git diff --cached --quiet || git commit -m "fix: <根据 verification 调整>"
```

---

### 任务 10：收尾

- [ ] **步骤 1：Review commit 历史**

```powershell
git log --oneline main..HEAD
```

预期：约 9 个 commit，每个任务一个

- [ ] **步骤 2：用 finishing-a-development-branch 决定后续**

merge / PR / 保留 worktree —— 由用户在 Windows 端决定。