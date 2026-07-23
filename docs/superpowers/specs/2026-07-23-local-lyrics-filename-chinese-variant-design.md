# 本地歌词库文件名繁简兼容设计

日期：2026-07-23  
状态：已批准

## 需求

从本地歌词库读取/搜索 `.lrc` 时，Spotify 曲目元数据（Artist / Album / Name）与磁盘文件名若仅为繁简体差异，仍应能命中。

覆盖：

- `LocalLyricsProvider.FindFile`（主加载 / 兜底链）
- `LocalLyricsSearchProvider.Search`（primary 精确 + Artist+Name 模糊）

## 非目标

- 不改变 `ImportAsync` 写入命名（仍用原样元数据）
- 不改变歌词正文规范化（仍由 `LyricsTextNormalizer` 统一 `t2s`）
- 不做拼音、全半角、编辑距离等其它归一化

## 方案

抽取共享匹配辅助（如 `ChineseFilenameMatcher`），基于已有 `OpenccNetLib` 提供 `t2s` / `s2t`，供 FindFile 与 Search 复用。

### 匹配顺序

1. **原样**：保持现有精确匹配与 Album → legacy（`Artist - Name.lrc`）回退
2. **未命中再试繁简**：对 Artist / Album / Name 分别取原样、`t2s`、`s2t` 变体，按现有模板构造候选文件名（含 legacy）再比；模糊路径则对 Artist / Name 子串也用变体做 `Contains`
3. **大小写**：继续 `OrdinalIgnoreCase` / `ToLowerInvariant`

### 多命中优先级

当繁简回退后命中多个文件时：

1. 文件名整体更偏简体（与 `t2s(文件名)` 相等）优先
2. 其次更偏繁体（与 `s2t(文件名)` 相等）
3. 再按文件名长度升序（与现有 Search 短名优先一致）

主加载 `FindFile` 取优先级最高的一个；Search 按同一优先级排序后全部返回（路径去重不变）。

### 成功标准

| 场景 | 期望 |
|------|------|
| 元数据与文件名完全一致 | 仍命中（回归） |
| 元数据简体、文件名繁体（或反之） | 命中 |
| Album 非空时的 legacy 回退 + 繁简差异 | 命中 |
| 库中同时有简体名与繁体名 | 优先选用简体文件名 |
| Search 模糊：Artist/Name 繁简不一致 | 仍能进候选列表 |
| 导入新文件 | 文件名仍按原样元数据生成 |

### 文件变更（预期）

| 文件 | 变更 |
|------|------|
| 新增共享匹配辅助类 | `t2s`/`s2t` 变体生成与多命中排序 |
| `LocalLyricsProvider.cs` | `FindFile` 接入繁简回退 |
| `LocalLyricsSearchProvider.cs` | primary + 模糊接入繁简回退与排序 |
| 对应单元测试 | 覆盖上表成功标准 |

## 与既有繁简能力的关系

- 正文：`LyricsTextNormalizer`（仅 `t2s`）不变
- 文件名：本规格新增双向变体，仅用于匹配，不改写磁盘文件名
