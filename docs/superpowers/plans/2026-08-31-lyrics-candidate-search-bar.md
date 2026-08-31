# 歌词版本选择窗口搜索栏与标题栏改造 Implementation Plan

> **For agentic workers:** REQUIRED: Use superpowers:subagent-driven-development (if subagents available) or superpowers:executing-plans to implement this plan. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 给 `LyricsCandidatePickerWindow` 增加综合搜索框（点按钮/回车触发、只搜当前选中库）、锁定打开时歌曲的标题栏（最小化+关闭两个控制按钮），去掉"刷新"按钮。

**Architecture:** 分层改动：UI 层（窗口 xaml/cs 的标题栏与搜索栏）+ 服务层（`ILyricsSearchService` 新增关键词搜索 `SearchByKeywordAsync`，LRCLIB/Netease/Local 三分支各自实现）。UI 只消费统一接口，无业务逻辑。TDD：先写服务层失败测试，再实现，最后接 UI。

**Tech Stack:** C# / .NET 8 / WPF-UI 3.1.1 / xUnit。构建与测试命令统一 `dotnet build|test ABLyrics.sln`。

**Spec:** `docs/superpowers/specs/2026-08-31-lyrics-candidate-search-bar-design.md`

---

## 文件结构（本次改动）

| 文件 | 角色 | 动作 |
|------|------|------|
| `src/ABLyrics.App/Services/Lyrics/ILyricsSearchService.cs` | 接口 | 修改：加 `SearchByKeywordAsync` |
| `src/ABLyrics.App/Services/Lyrics/LyricsSearchService.cs` | 关键词搜索分支实现 | 修改 |
| `src/ABLyrics.App/Services/Lyrics/LrcLibClient.cs` | LRCLIB 关键词入口 | 修改 |
| `src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs` | Local 关键词模糊匹配 | 修改 |
| `src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml` | 标题栏 + 搜索栏 | 修改 |
| `src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml.cs` | 锁定语义 + 搜索触发 | 修改 |
| `tests/ABLyrics.App.Tests/LrcLibClientSearchTests.cs` | LRCLIB 测试 | 修改/扩展 |
| `tests/ABLyrics.App.Tests/LyricsSearchServiceTests.cs` | 服务层测试 | 修改/扩展 |
| `tests/ABLyrics.App.Tests/LocalLyricsSearchProviderTests.cs` | Local 测试 | 修改/扩展 |

> 服务层先于 UI 层完成（Task 1-4），UI 层最后接（Task 5）。每 Task 独立可跑可提交。

---

## Chunk 1: 服务层关键词搜索

### Task 1: `LrcLibClient` 新增关键词搜索入口

**Files:**
- Modify: `src/ABLyrics.App/Services/Lyrics/LrcLibClient.cs`
- Test: `tests/ABLyrics.App.Tests/LrcLibClientSearchTests.cs`

- [ ] **Step 1: 写失败测试**

在 `LrcLibClientSearchTests.cs` 末尾追加以下测试（沿用已有 `StubHandler` / `NewClient` 辅助）：

```csharp
[Fact]
public void SearchByKeyword_EmptyKeyword_ReturnsEmpty()
{
    var handler = new StubHandler();
    var client = NewClient(handler);
    var result = client.SearchByKeywordAsync("  ", CancellationToken.None).GetAwaiter().GetResult();
    Assert.Empty(result);
    Assert.Null(handler.LastQuery); // 空关键词不应发请求
}

[Fact]
public void SearchByKeyword_NonEmpty_ParsesArray()
{
    var handler = new StubHandler();
    handler.Enqueue(HttpStatusCode.OK, """[{"id":1,"trackName":"晴天","artistName":"周杰伦","albumName":"七里香","duration":269,"syncedLyrics":"[00:01]test","plainLyrics":null}]""");
    var client = NewClient(handler);
    var result = client.SearchByKeywordAsync("晴天 周杰伦", CancellationToken.None).GetAwaiter().GetResult();
    Assert.Single(result);
    Assert.Contains("q=", handler.LastQuery!);
    Assert.Contains("%E6%99%B4%E5%A4%A9", handler.LastQuery!); // 晴天 被 URL 编码
    Assert.Equal(269000, ((LrcLibSearchHit)result[0]).DurationMs);
}

[Fact]
public void SearchByKeyword_Non2xx_ReturnsEmpty()
{
    var handler = new StubHandler();
    handler.Enqueue(HttpStatusCode.InternalServerError, "");
    var client = NewClient(handler);
    var result = client.SearchByKeywordAsync("晴天", CancellationToken.None).GetAwaiter().GetResult();
    Assert.Empty(result);
}
```

> 需要 `using System.Threading;`（文件已有）。`NewClient` 已存在于该文件。

- [ ] **Step 2: 跑测试验证失败**

Run: `dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SearchByKeyword" -v`
Expected: FAIL — `SearchByKeywordAsync` 未定义（编译错误或方法不存在）

- [ ] **Step 3: 实现最小代码**

在 `LrcLibClient.cs` 中新增 public 方法（放在 `SearchAsync` 之后）：

```csharp
/// <summary>
/// 手动关键词搜索：把用户输入的原始关键词直接作为 <c>q=</c> 发到 /api/search。
/// 与 <see cref="SearchAsync(string,string,string,CancellationToken)"/>（走曲目元数据
/// 构造关键词）不同的入口：这里不拼 artist、不做 TrackNameKey 预过滤，
/// 让用户完全控制搜索词。关键词为空 → 空列表。
/// </summary>
public async Task<IReadOnlyList<LrcLibSearchHit>> SearchByKeywordAsync(
    string keyword,
    CancellationToken cancellationToken = default)
{
    keyword = LyricsTextNormalizer.Normalize(keyword);
    if (string.IsNullOrWhiteSpace(keyword))
    {
        return Array.Empty<LrcLibSearchHit>();
    }

    var query = $"search?q={Uri.EscapeDataString(keyword)}";

    try
    {
        using var response = await _httpClient.GetAsync(query, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return Array.Empty<LrcLibSearchHit>();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var items = await JsonSerializer.DeserializeAsync<List<LrcLibSearchItem>>(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (items is null || items.Count == 0)
        {
            return Array.Empty<LrcLibSearchHit>();
        }

        var hits = new List<LrcLibSearchHit>(items.Count);
        foreach (var item in items)
        {
            if (item is null) continue;
            hits.Add(new LrcLibSearchHit(
                Id: item.Id,
                TrackName: item.TrackName ?? string.Empty,
                ArtistName: item.ArtistName ?? string.Empty,
                AlbumName: item.AlbumName ?? string.Empty,
                DurationMs: (int)Math.Round(item.Duration * 1000.0),
                SyncedLyrics: item.SyncedLyrics,
                PlainLyrics: item.PlainLyrics));
        }
        return hits;
    }
    catch (OperationCanceledException)
    {
        throw;
    }
    catch
    {
        return Array.Empty<LrcLibSearchHit>();
    }
}
```

> `LyricsTextNormalizer.Normalize` 已存在于本项目（做繁简转换）；若其处理空串安全则直接用。

- [ ] **Step 4: 跑测试验证通过**

Run: `dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SearchByKeyword" -v`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add -f src/ABLyrics.App/Services/Lyrics/LrcLibClient.cs tests/ABLyrics.App.Tests/LrcLibClientSearchTests.cs
git commit -m "feat: LrcLibClient 手动关键词搜索入口"
```
> 注：全局 gitignore 忽略 `docs/`，但 src/tests 不在其内，无需 `-f`；如加不进再补 `-f`。

---

### Task 2: `LyricsSearchService` 新增关键词搜索（LRCLIB/Netease/Local 三分支）

**Files:**
- Modify: `src/ABLyrics.App/Services/Lyrics/ILyricsSearchService.cs`
- Modify: `src/ABLyrics.App/Services/Lyrics/LyricsSearchService.cs`
- Test: `tests/ABLyrics.App.Tests/LyricsSearchServiceTests.cs`

- [ ] **Step 1: 写失败测试（接口方法未定义 → 编译失败）**

在 `LyricsSearchServiceTests.cs` 追加：

```csharp
[Fact]
public async Task SearchByKeyword_Lrclib_CallsLrcClientKeyword()
{
    var handler = new StubHandler();
    handler.Enqueue(HttpStatusCode.OK, """[{"id":9,"trackName":"晴天","artistName":"周杰伦","duration":269,"syncedLyrics":"[00:01]ok","plainLyrics":null}]""");
    var svc = new LyricsSearchService(NewSettings(), BuildLrcLibClient(handler));
    var result = await svc.SearchByKeywordAsync("晴天", "LRCLIB");
    Assert.Single(result);
    Assert.Contains("q=%E6%99%B4%E5%A4%A9", handler.LastRequestUri?.Query);
}
```

> `LyricsSearchService` 已有 internal 测试构造 `LyricsSearchService(AppSettings, LrcLibClient)`；`NewSettings`/`BuildLrcLibClient`/`StubHandler` 文件里都有。

- [ ] **Step 2: 跑测试验证失败（编译失败 = 接口缺方法）**

Run: `dotnet build tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj`
Expected: FAIL / 编译错误 — `ILyricsSearchService.SearchByKeywordAsync` 不存在

- [ ] **Step 3: 接口加方法 + 实现分支**

`ILyricsSearchService.cs` 增加：

```csharp
/// <summary>
/// 手动关键词搜索：用用户输入的关键词在指定库下搜索候选。
/// library 取值与 <see cref="SearchAsync"/> 相同；未知库返回空数组。
/// </summary>
Task<IReadOnlyList<LyricsCandidate>> SearchByKeywordAsync(
    string keyword,
    string library,
    CancellationToken cancellationToken = default);
```

`LyricsSearchService.cs` 实现（放 `SearchAsync` 之后）：

```csharp
public Task<IReadOnlyList<LyricsCandidate>> SearchByKeywordAsync(
    string keyword,
    string library,
    CancellationToken cancellationToken = default)
{
    return library switch
    {
        "Local" => Task.FromResult(_localSearch.SearchByKeyword(keyword)),
        "LRCLIB" => SearchLrclibByKeywordAsync(keyword, cancellationToken),
        "Netease" => SearchNeteaseByKeywordAsync(keyword, cancellationToken),
        _ => Task.FromResult<IReadOnlyList<LyricsCandidate>>(Array.Empty<LyricsCandidate>()),
    };
}

private async Task<IReadOnlyList<LyricsCandidate>> SearchLrclibByKeywordAsync(
    string keyword,
    CancellationToken cancellationToken)
{
    var hits = await _lrcLibClient.SearchByKeywordAsync(keyword, cancellationToken).ConfigureAwait(false);
    if (hits.Count == 0)
    {
        return Array.Empty<LyricsCandidate>();
    }

    var result = new List<LyricsCandidate>(hits.Count);
    var filteredPlainOnly = 0;
    foreach (var hit in hits.OrderBy(h => h.DurationMs))
    {
        var (synced, plain) = LyricsTextNormalizer.NormalizeAll(hit.SyncedLyrics, hit.PlainLyrics);
        if (string.IsNullOrWhiteSpace(synced))
        {
            if (!string.IsNullOrWhiteSpace(plain)) filteredPlainOnly++;
            continue;
        }
        result.Add(new LyricsCandidate
        {
            Source = "LRCLIB",
            Label = BuildLrclibLabel(hit),
            SyncedLyrics = synced,
            PlainLyrics = plain,
            DurationMs = hit.DurationMs,
            Origin = new CandidateOrigin.Lrclib(hit.Id),
        });
    }
    return result;
}

private async Task<IReadOnlyList<LyricsCandidate>> SearchNeteaseByKeywordAsync(
    string keyword,
    CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(_settings.NetEase.MusicU))
    {
        return Array.Empty<LyricsCandidate>();
    }
    if (string.IsNullOrWhiteSpace(keyword))
    {
        return Array.Empty<LyricsCandidate>();
    }

    try
    {
        cancellationToken.ThrowIfCancellationRequested();
        var api = new Api();
        var search = await api.SearchNew(keyword).ConfigureAwait(false);
        var songs = search?.Result?.Songs;
        if (songs is null || songs.Length == 0)
        {
            return Array.Empty<LyricsCandidate>();
        }

        // 无 track.duration 可距离排序时取首条；保留 duration 次优匹配可后续增强
        var best = songs.First();

        var lyric = await api.GetLyric(best.Id).ConfigureAwait(false);
        var syncedRaw = lyric?.Lrc?.Lyric;
        var (synced, _) = LyricsTextNormalizer.NormalizeAll(syncedRaw, syncedRaw);
        var neteaseId = long.TryParse(best.Id, out var parsedId) ? parsedId : 0L;

        return new[]
        {
            new LyricsCandidate
            {
                Source = "Netease",
                Label = best.Name ?? keyword,
                SyncedLyrics = synced,
                PlainLyrics = synced,
                DurationMs = (int)best.Duration,
                Origin = new CandidateOrigin.Netease(neteaseId),
            },
        };
    }
    catch (OperationCanceledException)
    {
        throw;
    }
    catch
    {
        return Array.Empty<LyricsCandidate>();
    }
}
```

> 注意：`SearchLrclibByKeywordAsync` 手动搜索无 duration 基准，故按 `h.DurationMs` 升序（不再按与 track 距离排序）。复用现有 `BuildLrclibLabel` 与 `LyricsTextNormalizer`。

- [ ] **Step 4: 新增 Local 分支测试（先留待 Task 3 的 `SearchByKeyword` 实现后一起绿）**

本 Task 先只跑 LRCLIB 分支测试；Local 分支在 Task 3 收敛。

Run: `dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SearchByKeyword_Lrclib" -v`
Expected: PASS

- [ ] **Step 5: 提交**

```bash
git add src/ABLyrics.App/Services/Lyrics/ILyricsSearchService.cs src/ABLyrics.App/Services/Lyrics/LyricsSearchService.cs tests/ABLyrics.App.Tests/LyricsSearchServiceTests.cs
git commit -m "feat: ILyricsSearchService 关键词搜索（LRCLIB/Netease 分支）"
```

---

### Task 3: `LocalLyricsSearchProvider` 关键词模糊匹配 + 服务层 Local 分支

**Files:**
- Modify: `src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs`
- Modify: `src/ABLyrics.App/Services/Lyrics/LyricsSearchService.cs`（Local 分支已引用 `SearchByKeyword`）
- Test: `tests/ABLyrics.App.Tests/LocalLyricsSearchProviderTests.cs`

- [ ] **Step 1: 写失败测试**

`LocalLyricsSearchProviderTests.cs` 追加（假定测试文件已有创建临时 `.lrc` 的辅助方法，若无则加）：

```csharp
[Fact]
public void SearchByKeyword_MatchesFileName()
{
    var provider = BuildProvider(); // 指向含 "周杰伦 - 七里香 - 晴天.lrc" 与 "其他.lrc" 的临时目录
    var result = provider.SearchByKeyword("晴天");
    Assert.Single(result);
    Assert.Equal("周杰伦 - 七里香 - 晴天", result[0].Label);
}

[Fact]
public void SearchByKeyword_NoMatch_ReturnsEmpty()
{
    var provider = BuildProvider(); // 空目录或无关文件
    var result = provider.SearchByKeyword("不存在的歌");
    Assert.Empty(result);
}

[Fact]
public void SearchByKeyword_ContentMatch_ReturnsHit()
{
    var provider = BuildProvider(); // 含一个文件名无关但内容含关键词的 .lrc
    var result = provider.SearchByKeyword("lrcTag");
    Assert.NotEmpty(result);
}
```

> 若测试文件尚无 `BuildProvider()` 辅助，参考现有 `LocalLyricsSearchProvider` 用 AppSettings 构造（可设 `Lyrics.LocalPath` 指向临时目录）。

- [ ] **Step 2: 跑测试验证失败**

Run: `dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SearchByKeyword" -v`
Expected: FAIL — `SearchByKeyword` 方法不存在

- [ ] **Step 3: 实现 `SearchByKeyword`**

`LocalLyricsSearchProvider.cs` 新增 public 方法：

```csharp
/// <summary>
/// 手动关键词模糊匹配：按文件名（含扩展名去之）子串不区分大小写，
/// 或文件内容包含关键词（不区分大小写）命中。返回候选按文件名短度升序。
/// </summary>
public IReadOnlyList<LyricsCandidate> SearchByKeyword(string keyword)
{
    if (string.IsNullOrWhiteSpace(keyword))
    {
        return Array.Empty<LyricsCandidate>();
    }
    if (!Directory.Exists(_libraryPath))
    {
        return Array.Empty<LyricsCandidate>();
    }

    var needle = keyword.Trim();
    var matches = new List<(string path, string fileName)>();
    try
    {
        foreach (var file in Directory.EnumerateFiles(_libraryPath, "*.lrc"))
        {
            var fname = Path.GetFileNameWithoutExtension(file);
            if (fname.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                matches.Add((file, Path.GetFileName(file)));
                continue;
            }
            // 文件名未命中 → 试内容
            try
            {
                var content = File.ReadAllText(file);
                if (content.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matches.Add((file, Path.GetFileName(file)));
                }
            }
            catch
            {
                // 读取失败跳过
            }
        }
    }
    catch
    {
        return Array.Empty<LyricsCandidate>();
    }

    matches.Sort((a, b) => a.fileName.Length.CompareTo(b.fileName.Length));

    var result = new List<LyricsCandidate>(matches.Count);
    foreach (var (path, _) in matches)
    {
        string content;
        try { content = File.ReadAllText(path); }
        catch { continue; }
        result.Add(new LyricsCandidate
        {
            Source = "Local",
            Label = Path.GetFileNameWithoutExtension(path),
            SyncedLyrics = content,
            PlainLyrics = content,
            DurationMs = 0,
            Origin = new CandidateOrigin.Local(path),
        });
    }
    return result;
}
```

> 内容匹配需读每个文件，量大时成本可接受（手动搜索低频）。`DurationMs=0` 因手动搜索无曲目时长基准。

- [ ] **Step 4: 跑全部 SearchByKeyword 测试（Local + LRCLIB + 服务层 Local 分支）**

Run: `dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SearchByKeyword" -v`
Expected: PASS

- [ ] **Step 5: 提交**

```bash
git add src/ABLyrics.App/Services/Lyrics/LocalLyricsSearchProvider.cs src/ABLyrics.App/Services/Lyrics/LyricsSearchService.cs tests/ABLyrics.App.Tests/LocalLyricsSearchProviderTests.cs
git commit -m "feat: Local 本地关键词模糊搜索 + 服务层 Local 分支"
```

---

## Chunk 2: UI 层

### Task 4: `LyricsCandidatePickerWindow` 标题栏 + 搜索栏 + 锁定语义

**Files:**
- Modify: `src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml`
- Modify: `src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml.cs`

- [ ] **Step 1: 前置验证基线（确保当前可构建）**

Run: `dotnet build ABLyrics.sln`
Expected: BUILD SUCCESS

- [ ] **Step 2: XAML 改动**

`LyricsCandidatePickerWindow.xaml`：
1. 窗口加 `ResizeMode="NoResize"`、`ExtendsContentIntoTitleBar="True"`（WPF-UI `FluentWindow` 支持该属性，让标题栏并入自绘区）。
2. **移除**顶部 `Row 0` 的 `DockPanel`（`库下拉框 + TrackInfoText`）。
3. 新增顶部搜索行（Row 0 位置改为搜索区）：

```xml
<!-- Row 0: 库 + 搜索栏 -->
<DockPanel Grid.Row="0" Margin="12,8">
    <TextBlock Text="库:" VerticalAlignment="Center" Margin="0,0,8,0"/>
    <ComboBox x:Name="LibraryCombo" Width="140" SelectionChanged="OnLibrarySelectionChanged"/>
    <Button x:Name="SearchButton" Content="搜索" Padding="12,4" DockPanel.Dock="Right" Margin="12,0,0,0"
            Click="OnSearchClick" ToolTip="按当前关键词搜索当前库（Enter 亦可）"/>
    <TextBox x:Name="SearchBox" VerticalAlignment="Center" Margin="12,0,0,0"
             KeyDown="OnSearchBoxKeyDown" ToolTip="输入关键词，回车或点搜索"/>
</DockPanel>
```

> 说明：`TextBox` 占剩余宽度（`*` 由 DockPanel 最后元素隐式填充）。

4. **移除**底部 `DockPanel` 里的"刷新"按钮（`<Button Content="刷新" ... Click="OnRefreshClick"/>`），保留"应用所选版本"与"关闭"。

- [ ] **Step 3: Code-behind 改动**

`LyricsCandidatePickerWindow.xaml.cs`：

1. **锁定语义**：`RebindForTrack` 改为——窗口一旦初始化过（`_currentTrack != null` 已设），后续调用**不再**替换 `_currentTrack` / 不清空候选 / 不重搜。仅当窗口从未绑定过任何曲目时才初始化。

```csharp
public void RebindForTrack(TrackInfo? track)
{
    // 锁定语义：窗口绑定过曲目后不再随切歌变化（用户想搜新歌就关掉重开）。
    if (_currentTrack is not null)
    {
        if (!IsVisible)
        {
            Show();
            Activate();
        }
        return;
    }

    _currentTrack = track;
    InitWindowForTrack(); // 抽取原有初始化逻辑
}
```

> 将原 `RebindForTrack` 中"track 非空且相同就只 Show/Activate"及"track 变化就重绑"的逻辑合并替换为上述锁定判断。

2. **标题栏设置**：抽取 `InitWindowForTrack()`，其中设置 `Title`:

```csharp
private void InitWindowForTrack()
{
    if (_currentTrack is null)
    {
        Title = "选择歌词版本";
        TrackInfoText.Visibility = Visibility.Collapsed; // 若无曲目则不显示搜索区仅占位
        StatusText.Text = "暂无曲目：请先开始播放";
        LibraryCombo.IsEnabled = false;
        UpdateSelectionSummary();
        return;
    }

    Title = BuildWindowTitle(_currentTrack);
    SearchBox.Text = _currentTrack.Name ?? string.Empty;
    LibraryCombo.IsEnabled = true;
    var library = LibraryCombo.SelectedValue as string;
    if (!string.IsNullOrEmpty(library))
    {
        _ = SearchAsync(_currentTrack, library, useKeyword: false);
    }
}

private static string BuildWindowTitle(TrackInfo track)
{
    var album = string.IsNullOrWhiteSpace(track.Album) ? "" : $"({track.Album})";
    return $"选择歌词版本 — {track.Artist}《{track.Name}》{album}";
}
```

> 注：测试里 `TrackInfoText` 若被移除则需适配；本方案将 `TrackInfoText` TextBlock 从 XAML 移除，故上述代码不引用它——改为只用 `Title` / `SearchBox`。请以实际 XAML 为准调整（若仍保留 TrackInfoText 占位则保留引用）。

3. **搜索触发**：新增两个 handler：

```csharp
private void OnSearchClick(object sender, RoutedEventArgs e)
{
    _ = RunManualSearchAsync();
}

private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
{
    if (e.Key == Key.Enter)
    {
        e.Handled = true;
        _ = RunManualSearchAsync();
    }
}

private async Task RunManualSearchAsync()
{
    if (_currentTrack is null) { StatusText.Text = "暂无曲目"; return; }
    var keyword = SearchBox.Text;
    var library = LibraryCombo.SelectedValue as string;
    await SearchByKeywordAsync(keyword, library);
}
```

4. **搜索逻辑**：现有 `SearchAsync(TrackInfo, string)` 是"曲目元数据搜索"。新增 `SearchByKeywordAsync(keyword, library)` 调服务层新接口，复用候选灌入与覆盖标记逻辑（抽公共 `PopulateCandidates(results, key)`）。`OnRefreshClick` 删除（按钮已移除）。

> 新增 `using System.Windows.Input;`（若未隐式引入 `Key`/`KeyEventArgs`）。

- [ ] **Step 4: 构建 + 已有测试**

Run: `dotnet build ABLyrics.sln`
Expected: BUILD SUCCESS

Run: `dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj`
Expected: 全绿（无 UI 单元测试断言标题/搜索，若已有则补充）

- [ ] **Step 5: 提交**

```bash
git add src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml src/ABLyrics.App/Views/LyricsCandidatePickerWindow.xaml.cs
git commit -m "feat: 选版本窗口标题栏(锁定歌曲+最小化关闭)与搜索栏"
```

---

## Chunk 3: 收尾

### Task 5: 全量验证 + 文档更新

**Files:**
- Modify: `docs/AGENT_CONTEXT.md`（如存在，更新搜索语义说明）——可选

- [ ] **Step 1: 全量构建 + 测试**

Run:
```
dotnet build ABLyrics.sln
dotnet test ABLyrics.sln
```
Expected: BUILD SUCCESS + 全部测试通过

- [ ] **Step 2: 手动验收清单**

按 spec 验收清单手测（需 Windows 图形环境）：
- 播放《晴天》打开选版本窗口 → 标题「选择歌词版本 — 周杰伦《晴天》(七里香)」，自动出 LRCLIB 候选
- 播放器切歌 → 窗口不变
- 改搜索框 → 点搜索/回车 → 按词重搜当前库
- 切库到 Netease → 同词搜 Netease；切 Local → 本地模糊
- 标题栏只有最小化+关闭；关闭=单例 Hide
- 无"刷新"按钮

- [ ] **Step 3: 提交（若 docs 有改动）**

```bash
git add docs/AGENT_CONTEXT.md
git commit -m "docs: 更新搜索语义说明"  # 仅在确有改动时执行
```

---

## 验证方式汇总

- 服务层：`dotnet test tests/ABLyrics.App.Tests/ABLyrics.App.Tests.csproj --filter "FullyQualifiedName~SearchByKeyword"`
- 全量：`dotnet test ABLyrics.sln`
- 构建：`dotnet build ABLyrics.sln`（零警告基线）
- 手动：spec 验收清单（Windows 图形环境）

## 风险与注意

- WPF-UI 3.1.1 `FluentWindow` 的标题栏覆盖属性名需按版本确认（`ExtendsContentIntoTitleBar` 为 WPF-UI 3.x 标准属性；若该版本不支持，回退到 `WindowStyle="None"` + 自绘按钮）。
- `RebindForTrack` 锁定后，App 层若在首次打开前多次调用（如窗口未加载即切歌），首绑仍取第一次传入的 track；行为符合"锁定打开时那首歌"。
- 手动搜索 LRCLIB 无 duration 基准 → 结果按 `DurationMs` 升序，不按与曲目距离排序（有意为之）。
- Local 内容匹配需读盘，手动搜索低频，性能可接受。
