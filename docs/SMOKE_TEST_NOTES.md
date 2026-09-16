# SMTC 冒烟验证记录（2026-09-16）

## 首次冒烟：暴露一个致命 bug

Task 15（App 装配）完成后首次真机冒烟，发现：

**现象**：App 启动正常、`IsRunning=True`、轮询按 1 秒稳定运行，
但 `GetSnapshotAsync` **每次都返回 null** → 听不到任何歌、审计日志不产生。

## 根因：WinRT 异步操作被当同步用

`SystemMediaSessionReader.ReadCurrentSessionAsync` 原实现：

```csharp
var mediaResult = session.TryGetMediaPropertiesAsync();
var media = mediaResult.Status == AsyncStatus.Completed ? mediaResult.GetResults() : null;
```

**`TryGetMediaPropertiesAsync()` 是 WinRT 异步操作**，调用后立即检查 `Status`
几乎总是 `Started`（在轮询线程/后台线程上尤其如此）→ `media = null`
→ `TrackTitle` 为空 → `HasTrack = false` → 整个快照返回 `null`。

### 实测证据（独立探针）

| 取值方式 | 结果 |
|---------|------|
| 调用后**立刻**检查 `Status`（后台线程） | `Status = Started` → 取不到值 |
| 调用后**立刻**检查 `Status`（STA 线程） | `Status = Started`（偶发能取到，时序竞态） |
| **`await` 等待完成** | ✅ 正确取到 `Title` / `Artist` |

## 修复

改为 `await`（并支持取消）：

```csharp
var media = await session.TryGetMediaPropertiesAsync()
    .AsTask(cancellationToken)
    .ConfigureAwait(false);
```

方法签名从 `Task<...>` 同步返回改为 `async Task<...>`。

## 验证结果（修复后）

```
PollAsync: snapshot=spotify.exe|when the party's over|billie eilish
progress-audit.jsonl: 13 条记录
```

审计日志样例：

```json
{"utc":"...","anchorPos":99684,"anchorAt":"...","computed":99594,
 "rawPosition":99684,"rawAt":"...","dev":90,"isPlaying":false,
 "trackId":"spotify.exe|when the party's over|billie eilish","line":""}
```

- `dev: 90`（rawPosition − computed）= 暂停时 `computed` 扣掉 syncOffset(150) 后
  与真实位置的差，符合预期（150 − 60 的取整等），**无漂移**
- 端到端链路：SMTC 读取 → 元数据 → TrackId 合成 → 审计写盘，全部打通

## 🔴 教训（写入铁律）

**WinRT 的 `IAsyncOperation` 必须 `await`（或 `.AsTask()` / `.GetAwaiter().GetResult()`），
绝不能「调用后立即检查 `Status`」当同步方法用。**

- 这种写法在单元测试里**发现不了**（fake reader 绕过了真实 WinRT）
- 只有**真机冒烟**才能暴露 —— 这正是本记录存在的意义

## 🔴 另一条教训：WinExe 的异常会被静默吞掉

`DevExceptionReporter.Show` 只写 `Console.Error`，而 App 是 `WinExe`（无控制台）
→ **异常输出全部丢失**，表现为「App 静默失败、毫无线索」。

排查此类问题的有效手段：**临时往文件写诊断日志**（本次即靠此法定位）。
