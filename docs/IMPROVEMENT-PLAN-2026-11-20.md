# EasyMovie 改进实施计划

> 计划日期：2026-11-20  
> 依据：`docs/AUDIT-UPGRADE-2026-11-20.md`  
> 代码基线：`df63c52fefb320951d43753b64ae3a61279ecffa`  
> 当前验证基线：构建 0 错误/0 警告；Tests 692 + Client.Tests 58 全通过；HeadlessTest 通过  
> 本文性质：实施计划。文档创建时未修改生产源码、数据库或设置。

---

## 0. 实施状态跟踪（2026-12-14 更新，main 实测）

| 批次 | 状态 | 落在 main 的交付物 | 证据 |
|---|---|---|---|
| M1 观看状态语义修正 | ✅ 完成 | `EasyMovie.Core/Services/WatchCompletionPolicy.cs`、`EasyMovie.Data/WatchCompletionService.cs`、播放器 `TimeChanged`/`EndReached` 接入、点击播放不再写已看 | `WatchCompletionPolicyTests`、`WatchCompletionServiceTests` |
| M2 关系图查询加固 | ✅ 完成 | `EasyMovie.Core/Models/MovieRelationItem.cs`、`EasyMovie.Data/MovieRelationQueryService.cs`、关系图海报按 Id 读 PosterCache、空库/无关联提示 | `MovieRelationQueryTests`（旧查询等价、无 BLOB、空库、300×8 规模） |
| M3 编译保护与文档基线 | ✅ 完成 | BackfillRunner 移除宽泛 NoWarn（复验 0 告警）；README 去掉固定测试数；旧方案归档；竞品文档清理无来源数字；本节状态表 | `dotnet build`、`dotnet test`、`acceptance/i18n-audit.js` |
| 真实 GUI 播放验收 | ⏳ 待人工 | 见 §15.5 三项 | 需 Windows + 界面环境 |

> 说明：§15 记录的是 2026-11-20 在 `feature/watch-reliability-relation-query` 分支上的自述结果；
> 该分支后来被改写，M1/M2 交付物未进入 main。上表是 main 上重新实现并实测后的状态。

---

## 1. 计划目标

本计划把审计报告的建议拆成可逐批验收的工程任务，核心目标不是继续增加页面，而是：

1. **让观看数据可信**：点击播放不再等价于已经看完。
2. **让标签和合集真正可用**：在不重爬外部数据源的前提下形成存量数据。
3. **让观看行为连续**：续播、队列、书签、截图、日记之间建立关联。
4. **让片库可迁移**：通过 NFO、本地图片和可验证备份降低对在线源的依赖。
5. **控制重构风险**：所有改动采用“备份—契约测试—最小修改—重建—实测—复核”的增量流程。

### 1.1 推荐执行顺序

```text
M0 基线与备份
  │
  ├─ M1 观看状态语义修正（首选第一批）
  ├─ M2 关系图查询与标签激活前置
  └─ M3 编译保护与文档基线
        │
        ▼
      M4 观影会话与日记数据模型
        │
        ├─ M5 队列、书签与截图
        └─ M6 合集建议、NFO 与本地图片
              │
              ▼
      M7 条件性结构升级（多版本 / FTS5 / 迁移包）
```

- **M1、M2、M3 相互独立**，但建议先做 M1，因为它直接修复数据污染。
- **M4 是后续连续观看功能的基础**，应在 M1 语义稳定后实施。
- **M7 不是既定任务**，必须由真实数据量、真实多版本文件或用户确认触发。

---

## 2. 统一实施规则

每个批次都必须满足以下流程，不允许跳过：

1. **备份**
   - 修改数据库结构前，使用一致性快照备份 `EasyMovie.db` 与 `cache.db`。
   - 记录当前提交、数据库大小、表行数与 `integrity_check`。
   - 涉及设置的改动不把 API Key、Cookie 写入仓库。
2. **先测试后修改**
   - 先补契约测试，明确期望行为。
   - 数据库结构测试必须使用真实 SQLite Provider，不能只依赖 InMemory。
3. **安全增量**
   - 每次只完成一个可回滚的工作包。
   - 禁止大爆炸式 MVVM 重写。
   - 不从 `cache.db` 臆造存量 Genres，不批量重爬受限数据源。
4. **验证**
   - `dotnet build EasyMovie.sln -c Debug`
   - `dotnet test --no-build`，显式设置足够超时。
   - `MovieListHeadlessTest.exe`
   - 针对改动的手工 GUI 场景实测；播放相关改动必须实际播放验证。
5. **证据归档**
   - 保存构建、测试、HeadlessTest 和关键 GUI 验证日志。
   - 更新报告中的状态，不把计划写成“已完成”。
6. **回滚**
   - 每个批次准备明确的回滚步骤。
   - 数据库迁移必须同时准备结构回滚脚本与数据备份。
   - 不自动删除、合并用户影片或清理用户笔记。

---

## 3. M0：备份、基线与分支准备

### 目标

锁定一个可恢复的出发点，避免后续数据模型改动无法回退。

### 工作项

| 编号 | 工作 | 产物 |
|---|---|---|
| M0-1 | 确认当前提交与工作区状态 | 基线记录 |
| M0-2 | 备份主库、缓存库、设置文件 | 带日期的离线备份 |
| M0-3 | 记录表行数、外部评分覆盖、数据库完整性 | 数据基线 |
| M0-4 | 保存构建、750 个测试、HeadlessTest 日志 | 验证基线 |
| M0-5 | 为第一批修改建立独立分支 | 可隔离的改动分支 |

### 验收标准

- 备份文件存在且能打开，主库 `integrity_check=ok`。
- 基线数据记录包括 292 部电影、14 条 WatchLog、281 条有效外部评分。
- 构建和 750 个测试结果可复现。
- 设置文件备份仅保存在本地安全位置，不进入版本库。

### 回滚

无需回滚；本阶段只创建备份和记录。

---

## 4. M1：观看状态语义修正（P0，优先实施）

### 目标

把“播放行为”和“看完行为”分开，停止误污染 WatchStatus、WatchLog、日历、热力图和推荐输入。

### 当前问题证据

- `EasyMovie.Client/Views/MovieListView.xaml.cs:1204-1236`
  - 在调用 `VideoPlayerHelper.Play` 前就把状态改为 `Watched`；
  - 同时写入只含 MovieId、WatchDate 的 WatchLog。
- `EasyMovie.Core/Enums/WatchStatus.cs` 当前只有 `NotWatched`、`WantToWatch`、`Watched`，没有“在看”状态。
- `VideoPlayerHost.xaml.cs` 已有 `Playing`、`EndReached`、`SavePosition` 等事件，可承接真实播放进度。

### 工作包 M1-1：建立纯逻辑完成判定

**涉及文件：**

- 新增：`EasyMovie.Core/Services/WatchCompletionPolicy.cs`
- 新增：`EasyMovie.Tests/Core.Tests/WatchCompletionPolicyTests.cs`

**规则：**

- 默认完成阈值：播放位置达到时长 90%。
- `EndReached` 视为完成。
- 未达到阈值且未结束时不改变 WatchStatus。
- 时长未知时只信 `EndReached`，避免误判。
- 同一播放会话只触发一次完成。
- 阈值以常量实现，不在第一批增加设置项。

**测试矩阵：**

| 场景 | 期望 |
|---|---|
| 打开后立刻退出 | 不写已看、不建 WatchLog |
| 播放到 89% | 不改变状态 |
| 播放到 90% | 标记已看一次 |
| EndReached | 标记已看一次 |
| 90% 与 EndReached 同时触发 | 幂等，不重复写日志 |
| 时长为 0 或未知 | 只信 EndReached |
| 手动标记已看 | 与自动完成逻辑互不冲突 |

### 工作包 M1-2：移除列表页的提前写入

**涉及文件：**

- `EasyMovie.Client/Views/MovieListView.xaml.cs`

**修改要点：**

- `PlayMovie_Click` 只做文件存在性检查、取得影片并调用统一播放入口。
- 删除“播放即 SetWatchStatus(Watched)”逻辑。
- 删除“播放即创建 WatchLog”逻辑。
- 保留播放失败提示。
- 不在此处直接持有或写入 `_context.WatchLogs`。

### 工作包 M1-3：在播放器完成事件中落库

**涉及文件：**

- `EasyMovie.Client/Views/VideoPlayerHost.xaml.cs`
- `EasyMovie.Core/Services/MovieService.cs`
- `EasyMovie.Data/WatchLogService.cs`
- 可能新增：`EasyMovie.Core/Interfaces/IWatchCompletionService.cs`

**修改要点：**

- 状态判断由 `WatchCompletionPolicy` 完成，UI 只负责取当前时间和总时长。
- `TimeChanged` 中的完成检查必须节流，不随每个回调写库。
- `EndReached` 与阈值完成共用同一个“本次播放已完成”标志。
- 完成时调用 `SetWatchStatusAsync`，不再使用全实体 Update。
- 完成日志创建收口到服务层，并做幂等检查。
- 所有 VLC 回调线程到 UI/数据库的路径遵守现有静态写锁约束：需要 UI 更新时用 `Dispatcher.BeginInvoke`，不能在持写锁时同步等 UI 线程。

### 工作包 M1-4：顺手修正列表窄写入

**涉及文件：**

- `EasyMovie.Client/Views/MovieListView.xaml.cs`

**修改要点：**

- `FavoriteToggle_Click` 改用 `ToggleFavoriteAsync`。
- `WatchStatusToggle_Click` 改用 `SetWatchStatusAsync`。
- 列表 UI 状态根据服务返回值更新，失败时不假装成功。
- 不再通过全实体 `UpdateAsync` 回写海报。

### 手动验收清单

- 点击播放后 2 秒退出：状态不变、无新 WatchLog。
- 播放到 90%：状态变已看，日志恰好新增一条。
- 同一天重复播放同一部：按定义生成或不生成日志，行为一致且可解释。
- 手动切换收藏：状态正确且不回写海报。
- 手动切换状态：状态正确且不回写海报。
- 文件缺失：提示正常，不改变观看状态。
- 播放过程中切解码器、全屏、迷你模式和关闭：不出现死锁。

### 验收标准

- 构建 0 错误。
- 新增测试与原有 750 个测试全部通过。
- HeadlessTest 通过。
- 手工播放验收全部通过。
- 数据库新增 WatchLog 数量与预期一致。
- 不修改历史数据；历史误标记不做自动清理。

### 回滚

- 代码 revert 到 M0 分支点。
- 若测试期间产生临时日志，仅删除本批次明确新增的测试库数据，不触碰真实库。

---

## 5. M2：关系图查询与标签激活前置（P0）

### 目标

在给 292 部影片补标签之前，先消除关系图读取完整电影实体和海报的隐患。

### 当前问题证据

- `EasyMovie.Client/Views/MovieRelationView.xaml.cs:54-60`
  - 全量读取 Movies；
  - `Include(MovieTags).ThenInclude(Tag)`；
  - 未见 `AsNoTracking()`、`AsSplitQuery()` 或窄投影。
- 当前 MovieTags 为 0，问题尚被数据掩盖。

### 工作包

| 编号 | 工作 | 涉及文件 |
|---|---|---|
| M2-1 | 新增关系图轻量 DTO | Core/Models 或 Data/Models |
| M2-2 | 用两条窄查询分别取电影字段和标签链接 | MovieRelationViewModel / RelationService |
| M2-3 | 海报改为按 Id 从 PosterCache 读取，缺失用占位图 | MovieRelationView.xaml.cs |
| M2-4 | 只读查询使用 AsNoTracking，多集合路径遵守拆分查询契约 | 关系图查询 |
| M2-5 | 建立带标签的合成数据基准 | 新 benchmark 测试 |
| M2-6 | 空数据、无关联、仅标签关联的界面提示补齐 | MovieRelationView.xaml / .cs |

### 验收标准

- 300 部电影、每部平均 8 个标签的合成库中，关系图加载无海报 BLOB 重复物化。
- 有标签、无标签、空库三种状态均有明确 UI 反馈。
- 标签数量增加后，查询时间增长不出现非线性暴涨。
- 原有 750 个测试及新增测试全部通过。

### 数据激活约束

- 不从 `cache.db` 凭空回填 Genres：当前缓存模型没有该字段。
- 不重新批量抓取豆瓣或其他受限源。
- 存量标签优先来自后续 NFO 导入、用户手工确认或用户主动更新单部影片元数据。

### 回滚

代码 revert；本阶段不改数据库结构。

---

## 6. M3：编译保护与文档基线（P0）

### 目标

恢复静态检查能力，并让文档与当前代码一致，减少后续误判。

### 工作包

| 编号 | 工作 | 涉及文件 |
|---|---|---|
| M3-1 | 移除 BackfillRunner 的宽泛 NoWarn | `EasyMovie.BackfillRunner/EasyMovie.BackfillRunner.csproj` |
| M3-2 | 按告警根因逐个修复，不用宽泛抑制 | BackfillRunner 源码 |
| M3-3 | 更新 README 测试数量与项目状态 | `README.zh-CN.md` |
| M3-4 | 将旧 MovieManager/早期方案标为 Archive | `docs/开发方案.md` |
| M3-5 | 清理竞品文档中无来源数字和自相矛盾矩阵 | `docs/同类型软件借鉴.md` |
| M3-6 | 建立升级状态跟踪表 | 本报告或新状态文档 |

### 验收标准

- 移除 NoWarn 后构建仍为 0 错误、0 警告。
- CS4014 使用显式 `_ =` 表达有意 fire-and-forget，不重新加回 NoWarn。
- README 不再出现与实测不符的固定测试数量。
- 历史文档有明确时间标记和 Archive 状态。
- 750 个测试和 HeadlessTest 全部通过。

### 回滚

代码与文档按文件 revert；无数据库改动。

---

## 7. M4：观影会话与日记模型（P1）

### 目标

把自动观看记录与用户主动日记分开，为日历、热力图、推荐和“继续观看”提供正确数据。

### 数据模型建议

新增 `WatchSession`：

| 字段 | 类型 | 用途 |
|---|---|---|
| Id | int | 主键 |
| MovieId | int | 关联影片 |
| StartedAtUtc | DateTime | 开始观看时间 |
| EndedAtUtc | DateTime? | 结束时间 |
| StartPositionMs | long | 开始位置 |
| EndPositionMs | long | 结束位置 |
| WatchedSeconds | int | 实际观看时长 |
| Completed | bool | 是否完成 |
| CompletionReason | string? | EndReached / Threshold / Manual |
| CreatedAtUtc | DateTime | 创建时间 |

`WatchLog` 保留用户日记语义，并建议新增 `WatchSessionId?`，用于把用户短评、评分、地点、同行人绑定到某次观看。

### 工作包

| 编号 | 工作 | 涉及文件 |
|---|---|---|
| M4-1 | 新增 WatchSession 实体与 EF 配置 | Core/Models、Data/Configurations |
| M4-2 | WatchLog 增加可选 SessionId | Core/Models、Data/Configurations |
| M4-3 | 实现结构补齐方法并接入启动/HeadlessTest | `EasyMovie.Client/DbHelper.cs`、`DbHelper.cs` |
| M4-4 | 新增 WatchSessionService | Core/Data |
| M4-5 | 播放器开始、退出、完成事件写入会话 | VideoPlayerHost |
| M4-6 | 统计/日历/热力图改为读取完成会话 + 无会话手工日志 | StatisticsService 与各 View |
| M4-7 | 日记编辑支持绑定会话 | WatchDiaryView、WatchLogDialog |
| M4-8 | 新增 SQLite 迁移与去重测试 | EasyMovie.Tests |

### 关键兼容规则

- 现有 14 条 WatchLog 保留，SessionId 为 null。
- 统计观看次数时：
  - 已完成且属于同一 MovieId、同一日期的 WatchSession 计一次；
  - 无 SessionId 的 WatchLog 作为历史手工记录保留；
  - 两者按 MovieId + 日期去重，避免双算。
- 同日多次观看保留多条 Session，日历按天聚合。
- 用户删除影片时同步删除关联 Session、WatchLog 和海报缓存。

### 验收标准

- 新库与旧库升级路径均通过。
- 开始、退出、续播、完成各生成正确 Session 状态。
- 14 条历史 WatchLog 不丢失、不误转为 Session。
- 日历和热力图在重复观看场景下计数正确。
- 备份恢复后 Session 与 WatchLog 关联保持完整。
- 所有测试与 HeadlessTest 通过。

### 回滚

- 恢复 M0 数据库备份。
- 代码 revert。
- 若仅回滚代码，新增列/表会保留但不被使用；不得直接删除用户数据。

---

## 8. M5：队列、书签与截图关联（P1）

### 目标

在已有“同目录自动连播”基础上，补成用户可感知、可控制的连续观看体验。

> 说明：当前 `VideoPlayerHost.PlayNext()` 已支持按同目录文件名自动续播下一部；本阶段不是从零做播放队列，而是增加显式队列和可控顺序。

### 工作包

| 编号 | 工作 | 说明 |
|---|---|---|
| M5-1 | 新增 PlaybackQueueService | Core 中维护纯队列状态，Client 负责 UI |
| M5-2 | 支持从电影列表、合集、搜索结果加入队列 | 不修改 Movie 表 |
| M5-3 | 队列 UI 显示当前、下一部、已播放，支持跳过和移除 | 避免继续膨胀 MainWindow |
| M5-4 | 新增 Bookmark 实体 | MovieId、PositionMs、Title、Note、ScreenshotPath、CreatedAt |
| M5-5 | 播放器时间轴显示书签并能跳转 | 复用 SeekTo |
| M5-6 | 截图保存到有界目录并与书签关联 | 不把大图 BLOB 写入主库 |
| M5-7 | 删除影片或书签时清理截图 | 与 PosterCache 删除规则一致 |
| M5-8 | 完成后提供可选短评/评分入口 | 不强制弹窗打断连播 |

### 验收标准

- 队列顺序稳定，缺失文件可跳过并提示。
- 续播位置、Session、书签时间互不冲突。
- 截图文件与书签一一对应，删除无孤儿。
- 连播过程中不出现 LibVLC 租约提前释放或播放器死锁。
- 新增测试与原有测试全部通过。

### 回滚

代码 revert；若为书签新增了表，恢复 M0 数据库备份后再撤回 schema 改动。

---

## 9. M6：合集建议、标签激活、NFO 与本地图片（P1）

### 目标

让用户无需反复联网，也能把已有片库整理成标签、合集和可迁移元数据。

### 工作包 M6-1：合集半自动建议

**涉及文件：**

- `EasyMovie.Data/CollectionService.cs`
- 新增合集建议服务
- 新增预览确认对话框

**流程：**

1. 扫描目录名和已有外部 Collection 信息。
2. 生成候选合集及成员预览。
3. 用户逐项确认后再写入。
4. 不自动删除重复影片，不自动合并不同物理文件。

### 工作包 M6-2：标签存量激活

- 从 NFO、JSON/CSV 或用户确认的元数据导入类型。
- 继续使用 `TagService.GetOrCreateByNameAsync` 保证幂等。
- 批量写入走现有桩实体与批量更新契约。
- 明确禁止“用 cache.db 猜类型”和“重新批量抓取”。

### 工作包 M6-3：NFO 与本地图片互通

**建议范围：**

- 读取 NFO：标题、原名、年份、简介、外部 ID、评分、标签、合集。
- 写入 NFO：上述字段加上用户评分和个人标签选择。
- 本地图片：`poster.jpg`、`movie.jpg`、`-poster.jpg` 等常见命名。
- 写入前备份原文件并显示差异。
- 不第一期处理电视剧和所有 Kodi 扩展字段。

**验收标准：**

- NFO 导出再导入，支持字段无丢失。
- 非法 XML 不破坏现有库。
- 外部图片下载失败时保留旧海报。
- 用户确认前任何合集/标签变更都不落库。
- 备份恢复覆盖新增标签、合集和关联。

### 回滚

- NFO 写入前保留原文件副本。
- 数据库改动使用 M0 或对应批次前的备份。
- 导入操作应提供“撤销本次导入”记录。

---

## 10. M7：条件性结构升级（P2，不默认启动）

### M7-A：多版本与多剪辑

**启动条件：**

- 用户确认确实有多部文件对应同一内容；
- 已明确区分画质版本和导演剪辑版；
- 接受修改 FolderWatcher 幂等键。

**模型：**

```text
Movie（内容身份）
  └─ MovieEdition（院线版 / 导演剪辑版）
       └─ MediaFile（路径、编码、分辨率、大小、状态）
```

**前置改造：**

- 替换 `IX_Movies_FilePath` 唯一索引。
- 明确 PlaybackPosition、WatchStatus、评分归属于哪一层。
- 去重界面只建议，不自动删除不同物理文件。

### M7-B：FTS5

**启动条件：**

- 真实库增长到数千部以上；或
- 统一基准下关键词查询 P95 超过 100 ms；或
- 用户明确反馈搜索卡顿并有可复现数据。

**执行方式：**

- 保留当前 `Contains + SearchIndex` 作为对照；
- 实现 FTS5 原型；
- 做结果一致性、中文与拼音覆盖、索引同步、迁移测试；
- 只有达到目标才替换。

### M7-C：版本化迁移包

**内容：**

- SQLite 一致性快照；
- NFO 与图片清单；
- 设置与筛选方案的非敏感配置；
- 清单文件与校验和；
- 恢复说明和版本号。

**暂不执行：**

- WebDAV 实时双向同步；
- 直接同步正在写入的 SQLite 文件；
- 云账号和自动冲突合并。

---

## 11. 测试补充计划

| 测试主题 | 新增测试位置建议 | 必须覆盖 |
|---|---|---|
| 观看完成判定 | `EasyMovie.Tests/Core.Tests/WatchCompletionPolicyTests.cs` | 89%/90%、EndReached、未知时长、幂等 |
| 窄列写入 | `MovieNarrowUpdateTests.cs` | 收藏、状态切换不回写海报 |
| WatchSession | 新测试文件 | 开始、退出、重复观看、跨日、完成原因 |
| SQLite 结构迁移 | 新测试文件 | 旧库升级、幂等执行、回滚备份 |
| 备份恢复 | `ImportExportServiceTests.cs` | 五类实体 + Session + Bookmark + 历史日志兼容 |
| 关系图查询性能 | 新 benchmark 测试 | 300 部 × 8 标签、无海报重复物化 |
| NFO 往返 | 新测试文件 | 字段完整、异常 XML、旧文件保留 |
| 队列与书签 | Core/Client.Tests | 顺序、缺失文件、跳转、删除清理 |

质量门禁沿用审计报告：

- 构建 0 错误，逐步恢复 0 非豁免警告。
- 原有 750 个测试不退化。
- HeadlessTest 每次 Client 改动后必须通过。
- 数据相关改动必须用真实 SQLite 测过迁移路径。
- 播放相关改动必须实际播放验证，不可用单元测试代替。

---

## 12. 风险登记

| 风险 | 影响 | 缓解 |
|---|---|---|
| 观看语义改变后历史统计口径变化 | 报表数字与旧版本不同 | 不回溯清理历史；报告中明确新口径 |
| WatchSession 结构升级失败 | 现有数据库不可用 | 一致性备份 + 幂等 schema helper + 回滚脚本 |
| 静态写锁与 UI 回调互等 | 播放或保存时死锁 | VLC 回调只设标志，UI 用 BeginInvoke，写库在 await 后 |
| 标签激活后海报重复读取 | 关系图卡顿、内存上涨 | M2 先窄投影与拆分查询，再做标签填充 |
| 批量导入误写标签或合集 | 用户数据被错误关联 | 预览确认、幂等服务、可撤销导入 |
| NFO 写入覆盖外部修改 | 其他播放器元数据丢失 | 写前备份 + 差异预览 |
| 自动合并重复影片 | 不同物理文件路径丢失 | 永远不自动合并，只给建议 |
| 文档继续漂移 | 后续重复修复或误判 | 每个批次结束同步状态文档 |

---

## 13. 决策点

| 决策点 | 何时确认 | 需要确认的内容 |
|---|---|---|
| D1 | M0 完成后 | 是否按建议先做 M1，而不是先做新功能 |
| D2 | M1 完成后 | 完成阈值是否固定 90%，还是加入可配置项 |
| D3 | M4 开始前 | 是否接受新增 WatchSession 表和 WatchLog.SessionId 列 |
| D4 | M5 开始前 | 队列是否需要持久化，还是仅当前会话有效 |
| D5 | M6 开始前 | NFO 是否只读取，还是允许写回影片目录 |
| D6 | M7 开始前 | 是否有真实多版本文件与搜索性能证据 |

---

## 14. 建议的第一批实施范围

**推荐第一批只做 M1 + M2：**

- M1 解决观看数据污染；
- M2 为后续标签激活消除查询隐患；
- 两者都不引入新数据库表，风险最低；
- 都有明确的纯逻辑测试和可手工验证场景；
- 完成后再决定是否进入 M4 的 session 表结构升级。

第一批完成定义：

1. 点击播放不再自动写“已看”。
2. 到 90% 或播放结束时只写一次完成状态与日志。
3. 列表收藏和状态切换使用窄列写入。
4. 关系图不再通过完整 Movie 实体读取海报 BLOB。
5. 构建、750+ 测试、HeadlessTest 和手工播放验收全部通过。
6. 保存前后对比证据，更新本计划状态。

**下一步：确认是否按“第一批 M1 + M2”执行；确认后再开始代码修改和备份。**

---

## 15. 实施状态（2026-11-20 更新）

> 本节在第一批实施完成后回填，记录真实执行结果、证据路径与未验证边界。历史数字以本节证据为准。
>
> ⚠️ **历史记录（2026-12-14 注）**：本节对应 `feature/watch-reliability-relation-query` 分支上的结果，
> 该分支已被改写，所列 M1/M2/M3 交付物当时并未进入 main；main 的当前状态以 §0 为准。

### 15.1 批次结论

| 工作包 | 状态 | 说明 |
|---|---|---|
| M0 备份与基线 | ✅ 完成 | 分支 `feature/watch-reliability-relation-query`；备份 `backups/20261120_m1m2_before/`（EasyMovie.db / cache.db / settings.json + baseline.json，两库 integrity=ok） |
| M1 观看状态语义修正 | ✅ 代码与自动验证完成 | 播放完成判定、幂等日志、列表窄列写入 |
| M2 关系图查询加固 | ✅ 完成 | 窄投影服务 + 海报按 Id 从 PosterCache 读取 + 空态提示 |
| M3 编译保护与文档基线 | ✅ 完成 | 移除 BackfillRunner 宽泛 NoWarn（实测零告警）；README/旧方案/竞品文档已校准 |
| 构建 / 全量测试 / Headless | ✅ 完成 | 见下方证据 |
| 真实 GUI 播放端到端验收 | ⏳ 待人工 | headless 环境无法真实播放视频，见 15.4 |

### 15.2 M1 交付物

- 新增 `EasyMovie.Core/Services/WatchCompletionPolicy.cs`：纯逻辑完成判定（90% 或 EndReached）。
- 新增 `EasyMovie.Data/WatchCompletionService.cs`：桩实体单列标脏写已看 + 同一影片当日仅一条 WatchLog + SaveChanges 后 Clear ChangeTracker。
- 修改 `MovieListView.xaml.cs`：收藏/状态切换改走窄列服务，`PlayMovie_Click` 不再点击即写"已看"。
- 修改 `VideoPlayerHost.xaml.cs`：`TimeChanged`/`EndReached` 触发判定，`Interlocked.CompareExchange` 保证单次播放只记录一次，VLC 回调经 `Dispatcher.BeginInvoke` 切回 UI 线程写库；失败重置标志保留重试。
- 测试：`WatchCompletionPolicyTests.cs` + `WatchCompletionServiceTests.cs`（新增 13 个用例）。

### 15.3 M2 交付物

- 新增 `EasyMovie.Core/Models/MovieRelationItem.cs`：构图专用轻量 DTO，不含 `PosterData`。
- 新增 `EasyMovie.Data/MovieRelationQueryService.cs`：两条独立窄查询（电影标量列 + 标签链接 `MovieId,TagName`），全部 `AsNoTracking()`，从源头消除多集合 Include 与海报 BLOB 物化；内存过滤谓词逐字段对齐旧查询。
- 修改 `MovieRelationView.xaml.cs`：改用查询服务；`MovieNode` 去掉 `byte[] PosterData`，海报按 Id 从 `PosterCache.GetThumbnailAsync` 读取并缓存；空态提示；`_isInitialized` 守门修复 XAML 初始化期 `SelectionChanged` 早触发的 NRE。
- 修改 `MovieRelationView.xaml` + 中英文字串：新增 `EmptyHint` 与 `Relation_EmptyLibrary` / `Relation_NoLinks`。
- 测试：`MovieRelationQueryTests.cs`（4 个用例：与旧查询逐字段等价、无实体跟踪/BLOB 物化、空库、300×8 规模基准）。
- HeadlessTest 增加关系图实例化 + 窄查询加载路径。

### 15.4 验证证据（本次实测）

| 项目 | 结果 | 证据日志 |
|---|---|---|
| 完整构建（8 项目） | 0 警告 / 0 错误 | `_audit_build_m2_fix_20261120.log` |
| 全量测试 | Client.Tests 58 + Tests 709，0 失败 | `_audit_test_final_20261120.log` |
| M1 专项测试 | 13 通过 | 本批构建期过滤运行 |
| M2 关系图专项 | 4 通过（含 300×8 基准 58s 内） | `_audit_test_m2_service_20261120.log` |
| Headless 启动 + 关系图 | 全通过；构图节点数 33；评分 281/292 | `_audit_headless_run_m2_relation_20261120.log` |
| 测试数量变化 | 692 → 705（+M1 13）→ 709（+M2 4） | 同上日志 |

测试数量口径说明：基线 Tests 为 692；M1 后 705；M2 后 709。Client.Tests 恒为 58。计划文档中"750 个测试"是 692+58 的旧表述，实际以本表为准。

### 15.4b M3 交付物与复验（2026-11-20 晚）

产物：

- `EasyMovie.BackfillRunner.csproj`：删除宽泛 `NoWarn`（CS4014 + 5 个 CS86xx）。**实测纠正**：强制 Rebuild 后 0 告警，说明该抑制是历史残留、当前代码无对应告警，无需逐条改码；`Directory.Build.props` 无全局 NoWarn 抑制（已核实）。`EasyMovie.Tools` 早在 M1（2026-09-20）已移除同类抑制，BackfillRunner 为最后遗漏项。
- `README.zh-CN.md`：删除两处「485+ 用例」固定数字（改为"见 dotnet test 输出"）；新增 Phase 21（观看语义 + 关系图窄投影）；补升级文档指引。
- `docs/开发方案.md`：顶部加 ARCHIVE 声明（MovieManager/.NET 9 早期方案已过时），正文保留原样。
- `docs/同类型软件借鉴.md`：删除无出处数字（2400 万用户 / 38.5% / 内存降低 35% / v5.2 等）；修正「竞品功能矩阵」中 EasyMovie 一列的矛盾项（合集、批量编辑、AI 功能按代码事实改 ✅，观影日记标注为"仅简易 WatchLog"）。
- `MovieRelationQueryTests.cs`（M2 遗留）：4 个测试方法由同步 `.GetAwaiter().GetResult()` 改为 `async Task` + `await`，消除 xUnit1031 告警（完整构建才暴露，属 M2 增量编译未覆盖）。

M3 复验证据：

| 项目 | 结果 | 证据日志 |
|---|---|---|
| 完整构建（8 项目，restore 后） | 0 警告 / 0 错误 | `_audit_m3_build_full4.log` |
| 全量测试 | Client.Tests 58 + Tests 709，0 失败 | `_audit_m3_test_full.log` |
| Headless（含关系图） | 全通过；构图 33 节点 | `_audit_m3_headless_run.log` |

> 说明：改 csproj 后 `--no-restore` 首次构建报 NETSDK1127（目标包未解析），属需重新 restore 的正常现象；restore 后恢复正常，非代码缺陷。

### 15.5 未验证边界（不假装完成）

- **真实 GUI 播放端到端**：headless 环境无法调用 LibVLC 真实解码播放。以下三项需在有界面的本机手工验收：
  1. 播放任意影片 2~5 秒后退出，列表观看状态仍为"未看"，WatchLogs 不新增；
  2. 播放到 90% 或自然结束，状态变"已看"且当日仅新增 1 条 WatchLog，重复回调不重复写；
  3. 列表收藏 / 状态切换后，影片海报与简介不被清空（窄列写入生效）。
- **关系图人工观感**：headless 已验证构图 33 节点无异常，但节点布局、海报占位图、空态文案的视觉效果需界面肉眼确认。
- 历史误标记的"已看"数据未做自动清理（符合计划约束）。

