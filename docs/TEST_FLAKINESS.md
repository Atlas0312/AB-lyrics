# ABLyrics 测试污染问题（已知，非缺陷）

## 现象

跑 `dotnet test` 时偶发 **2 个失败**，报错为：

```
System.IO.IOException : The process cannot access the file
'C:\Users\b\AppData\Local\ABLyrics\lyrics-behavior.json' because it is being used by another process.
```

失败测试：`PlaybackCoordinatorLocalMissingPromptTests.LocalSource_BehaviorOnAfterOff_RaisesForNewTracksOnly`（及同类）

## 根因

部分测试**写入真实用户数据目录** `%LOCALAPPDATA%\ABLyrics\`（而非临时目录），例如：

- `lyrics-behavior.json`
- 其它 `*Store` 类默认路径

当出现以下情况时，多个测试进程/同进程内并发用例会争抢同一文件 → `IOException`：

1. **同时跑两处测试**（例如主工作区 + worktree 并行）——本项目用 git worktree 做隔离开发，极易触发
2. 上一轮测试进程尚未完全退出时启动下一轮

## 判定

**测试设计缺陷，不是产品代码缺陷。**

## 处置

### 开发期间（当前做法）

- **不要并发跑测试**。主工作区与 worktree 不要同时执行 `dotnet test`。
- 出现这 2 个失败时，**单独重跑**即可确认（连续 3 次全绿即为正常）。

### 长期（可选改进，未实施）

让 `*Store` 测试统一注入临时目录（已有部分测试这样做，例如
`PlaybackStateStoreMigrationTests` 用 `Path.GetTempPath() + Guid`）。
彻底修法：为默认路径引入可覆盖的注入点，或加 xUnit collection 串行化。

> 若某次全量测试恰好 2 个失败且错误为上述 `IOException`，**先重跑再判断**，
> 不要当成真实回归去调试。

## 记录

- 2026-09-16 首次遇到：worktree 基线测试（与主工作区并发）
- 2026-09-16 再次遇到：Task 4+5 核验时（上一轮进程未退出）
