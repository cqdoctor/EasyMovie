# EasyMovie 代码分析与优化建议清单

> 分析日期：2026-12-14  
> 代码基线：`c89516f`（main，工作区无未提交改动）  
> 分析性质：**只读静态分析，未修改任何代码、未提交任何改动**  
> 规模：185 个 `.cs`（41,320 行）+ 32 个 `.xaml`；测试项目共 543 个 `[Fact]/[Theory]`（历史报告记录 750 个用例）

## 0. 分析边界与结论摘要

**验证边界**：当前 Linux 沙箱没有 dotnet/MSBuild/WPF，无法真实构建或运行测试；本文所有结论均来自源码与配置的逐行核对，行号可复查。文中“可能导致/存在风险”均指代码路径可推导出的后果，未声称已在真机复现。

**总体判断**：项目在“少读海报 BLOB”“定点更新”“多源限流熔断”“WAL 备份恢复”等方面已经做了大量针对性优化，方向正确。当前主要问题不再是“查询把全库海报读进内存”，而是：

1. **数据安全链路仍有缺口**：文件夹监控重复导入、全量恢复静默丢观影日志、CSV 导入整批回滚却回报成功、配置文件非原子写。
2. **写路径与 UI 线程的性能问题突出**：收藏/状态切换、详情保存、文件夹导入仍走整实体回写（含 86KB 海报）；SQLite 的“伪异步”让大量查询实际压在 UI 线程。
3. **MVVM 与 DI 基本名存实亡**：View 代码后置共 10,841 行，ViewModel 仅 199 行；服务多数在 View 里手工 `new`，DI 只覆盖少数空壳 VM。
4. **全局静态状态过多**：`AppSettings`、`DbHelper`、`MovieInfoFetcher._cache`、LibVLC、HttpClient 缓存都是进程级单例，配置热更新、并发与测试隔离都受影响。
5. **工程门禁不足**：CI 只在打 tag 时构建 Client，不跑测试、不做 PR 校验，750 个用例无法阻止回归。

**优先级定义**

| 级别 | 含义 | 处理建议 |
|---|---|---|
| P0 | 可能丢数据、产生错误数据、或稳定复现的功能错误 | 优先修复，并补回归测试 |
| P1 | 显著性能问题 / 关键架构缺陷 / 用户可感知的语义错误 | 近期版本处理 |
| P2 | 中长期可维护性、健壮性、扩展性问题 | 随功能迭代分批处理 |
| P3 | 代码卫生与一致性 | 顺手清理 |

---

## 1. P0：数据正确性与稳定性

| 编号 | 位置 | 问题与证据 | 建议 |
|---|---|---|---|
| P0-1 | [FolderWatcherService.cs:104-156](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/FolderWatcherService.cs#L104-L156)、[FolderWatcherService.cs:204-226](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/FolderWatcherService.cs#L204-L226)、[App.xaml.cs:504-553](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/App.xaml.cs#L504-L553) | 轮询兜底每 10 秒扫描一次；对“不在库中”的文件，会先 `_recentlyCreated.Remove` 再 `Add` 并再次触发 `NewFileDetected`（第 128-145 行），也就是**导入失败或仍在导入中的文件每 10 秒重试一次**。而 `App.OnNewFileDetected` 没有 in-flight 去重，导入本身要串行走多源网络（单部可达数秒），下一次轮询很可能对同一文件再发起一次导入，撞 `Movies.FilePath` 唯一索引后反复报错、刷日志、重复请求元数据。 | 增加“导入中路径集合 + 失败退避/最大重试次数”；轮询只负责发现，不负责无限重试；导入完成（无论成败）后写入终态标记。 |
| P0-2 | [ImportExportService.cs:343-355](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L343-L355)、[ImportExportService.cs:414-422](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L414-L422) | 全量恢复时按 `FilePath` 去重，重复影片被 `continue` 跳过，但旧 Id 没有写入 `pendingMovieIdMap`；随后恢复观影日志时 `movieIdMap.TryGetValue` 失败就直接 `continue`，**这些日志被静默丢弃**，结果页仍显示恢复成功。 | 去重时建立“旧 Id → 库中已存在影片 Id”的映射；无法映射的日志计入错误/跳过统计并明确提示，不能静默丢。 |
| P0-3 | [ImportExportService.cs:89-118](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L89-L118)、[ImportExportService.cs:161-186](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L161-L186) | CSV 导入逐行 `Add` 并在循环里先累加 `SuccessCount`，最后一次性 `SaveChanges`；任意一行命中 `FilePath` 唯一约束就会**整批回滚**，但 UI 仍按 `SuccessCount` 提示“导入 N 部”（[SettingsView.xaml.cs:153](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/SettingsView.xaml.cs#L153)）。此外 CSV 路径没有像 JSON 那样做 `FilePath` 去重（JSON 在 161-186 行有 `knownPaths`）。 | CSV 与 JSON 共用同一套去重/校验；按批提交并在提交成功后再累加成功数；失败时回填真实入库数量与失败原因。 |
| P0-4 | [AppSettings.cs:277-290](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/AppSettings.cs#L277-L290)、[VideoPlayerHost.xaml.cs:530-538](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/VideoPlayerHost.xaml.cs#L530-L538)、[PlayerOverlayWindow.xaml.cs:263-267](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/PlayerOverlayWindow.xaml.cs#L263-L267) | 每个属性 setter 都同步 `File.WriteAllText` 整份 settings.json；播放器音量滑块的每次 `ValueChanged` 都会触发一次落盘。`Save()` 无锁、非原子（直接覆盖目标文件），后台线程与 UI 线程同时写会交错，进程在写盘中途退出会留下截断 JSON，下次启动回退默认值，**API Key / Cookie 等配置丢失**。 | 设置写入合并/防抖（例如 500ms）并加锁；采用“写临时文件 + `File.Replace`”原子替换；音量等高频值只在拖动结束或关闭播放器时落盘。 |
| P0-5 | [MovieListView.xaml.cs:62](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L62)、[MovieListView.xaml.cs:71-97](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L71-L97)、[MovieListView.xaml.cs:83](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L83) | View 从 DI 取一个 `MovieDbContext` 并持有整个进程生命周期；首次加载时 `_ = LoadDataAsync()` 在后台用**同一个 context** 做引导写入，而用户此时可触发筛选/刷新走同一 context 查询。EF Core `DbContext` 非线程安全，并发操作会抛 “A second operation was started on this context”。同类长生命周期 context 还出现在 CategoryTagManageView、SettingsView、WatchCalendarView、OnlineSearchView、AddMovieToCollectionDialog 这 5 个 View，且这些 View 都没有实现 `IDisposable`。 | 每个操作创建短生命周期 context（或 `IDbContextFactory` + `await using`）；View 退出/窗口关闭时释放；禁止把同一个 context 同时交给后台任务和 UI 查询。 |

---

## 2. P1：性能、语义与架构

| 编号 | 位置 | 问题与证据 | 建议 |
|---|---|---|---|
| P1-1 | [MovieListView.xaml.cs:1160-1172](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L1160-L1172)、[MovieListView.xaml.cs:1175-1221](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L1175-L1221)、[MovieDetailView.xaml.cs:135](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieDetailView.xaml.cs#L135)、[MovieRepository.cs:317-323](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Repositories/MovieRepository.cs#L317-L323) | 列表里的收藏/观看状态切换仍是 `GetByIdAsync`（加载整行含 PosterData）→ 改字段 → `UpdateAsync`（`Movies.Update` 标脏全部列）。详情页保存同理。项目已有 `ToggleFavoriteAsync / SetWatchStatusAsync` 定点更新，但这些热路径没使用，等于每次点星标都重写约 86KB 海报。 | 收藏、状态、评分、分类、笔记全部改用既有单列更新；详情保存只提交实际变更列。 |
| P1-2 | [MovieListView.xaml.cs:1231-1255](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L1231-L1255) | 点击播放后先 `SetWatchStatusAsync(Watched)` 并写观影日志，**再**调用播放器；播放器初始化失败、文件损坏、用户立刻返回时，影片已经被标记“已看”并产生日志。 | 改为“播放成功确认”（`Playing` 事件或播放超过阈值）后再落“已看/日志”；失败只记录播放失败。 |
| P1-3 | [MovieListView.xaml.cs:1835-1909](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L1835-L1909) | 文件夹导入逐文件 `AddAsync`（一次事务/一次写锁），随后逐部 `GetByIdAsync` → `UpdateAsync`（整实体回写）→ `LoadMoviesAsync()`（**每部都重查并重绑整个列表**）→ `Task.Delay(600)`。100 部影片会产生 100 次列表重载和 100 次整行写库，耗时随片数平方增长。 | 用 `MovieBatchUpdater` 的分批写入；全部完成后只刷新一次列表；进度用轻量 UI 更新；不要在导入循环里等待 UI 刷新。 |
| P1-4 | [MovieListView.xaml.cs:1417](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L1417) | “批量获取信息”固定 `page: 1, pageSize: 1000`，超过 1000 部时只处理前 1000 部，且 UI 无任何提示或续跑入口，属于静默功能缺失。 | 按页循环取完全部，或明确显示“仅处理前 N 部”并提供继续处理。 |
| P1-5 | [FolderWatcherService.cs:82](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/FolderWatcherService.cs#L82)、[FolderWatcherService.cs:104-145](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/FolderWatcherService.cs#L104-L145)、[App.xaml.cs:289-307](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/App.xaml.cs#L289-L307) | 无论是否有文件事件，每 10 秒都递归枚举全部监控目录，并调用 `GetExistingPaths` 把库中**全部** FilePath 读成 HashSet。大库/网络盘/机械盘上这是持续 I/O 与数据库查询，且在启动时 `dueTime: 0` 立即执行，会和数据库预热抢锁。 | 只在事件静默期/定时低频做增量校验；已入库路径用增量集合维护；启动延迟首轮；对网络盘单独降频。 |
| P1-6 | [MovieRelationView.xaml.cs:56-61](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieRelationView.xaml.cs#L56-L61)、[MovieRelationView.xaml.cs:62-64](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieRelationView.xaml.cs#L62-L64) | 关系图直接 `Movies.Include(MovieTags)...ToListAsync()`，把全库 PosterData BLOB 和标签图一起物化；随后在 UI 线程同步跑 200 轮力导向布局（节点数平方级）。标签/影片增多后，打开页面会出现明显卡顿与内存峰值。 | 使用窄投影（Id/标题/导演/演员/国家/标签名）；布局放到后台并支持取消；按需加载节点详情。 |
| P1-7 | [MovieRepository.cs:108-243](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Repositories/MovieRepository.cs#L108-L243)、[MovieRepository.cs:245-306](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Repositories/MovieRepository.cs#L245-L306) | `SearchAsync` 与 `CountAsync` 各自维护一份约 130 行的筛选条件，字段、语义、空值处理必须手工保持一致；历史已多次出现筛选副本漂移。 | 抽出共享的 `IQueryable<Movie> ApplyFilters(...)`，Search/Count 只负责排序/分页/投影；用测试锁定两者条件一致。 |
| P1-8 | [RecommendationService.cs:74](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/RecommendationService.cs#L74)、[RecommendationService.cs:102](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/RecommendationService.cs#L102)、[RecommendationService.cs:125](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/RecommendationService.cs#L125)、[acceptance/i18n-audit.js:16](file:///workspace/EasyMovie-7q4dlmk5/acceptance/i18n-audit.js#L16) | 推荐理由 “同导演: X / 同类型: X / 高分佳片 / 近期热门 / 猜你喜欢” 是 Core 层硬编码中文，直接绑定到卡片 UI；英文界面会显示中文。I18n 审计脚本的扫描根目录只覆盖 `EasyMovie.Client`，Core/Tools 中会显示给用户的文案不在审计范围。 | 理由改为结构化枚举/参数（如 `ReasonKind.Director` + 名称），由 View 通过 `LanguageManager` 组装；把 i18n 审计扩展到 Core/Tools 的 UI 消息。 |
| P1-9 | [.github/workflows/release.yml:5-28](file:///workspace/EasyMovie-7q4dlmk5/.github/workflows/release.yml#L5-L28) | CI 仅在 `v*` tag 时触发，只 `dotnet build` Client 后发布；没有 `dotnet test`，没有 PR 校验，也不构建/运行 `EasyMovie.Client.Tests`、`MovieListHeadlessTest`。543 个测试特性对应的 750 个用例实际不构成合并门禁。 | 增加 PR/push 工作流：restore → build 全解决方案 → `dotnet test` 两个测试项目 → 运行 headless 冒烟；tag 发布复用同一构建产物。 |
| P1-10 | [MovieListView.xaml.cs:56-70](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L56-L70)、[App.xaml.cs:352-388](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/App.xaml.cs#L352-L388)、[ViewModels/MovieNewsViewModel.cs](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/ViewModels/MovieNewsViewModel.cs) | View 层 10,841 行 code-behind，而 11 个 ViewModel 合计仅 199 行，多数只是“持有 Service 的属性壳”。MovieListView 在构造函数里手工 `new MovieRepository/CategoryRepository/...` 装配服务，完全绕过 DI；`App.Services` 又被各 View 当服务定位器使用。Client 层共 81 个 `async void` 事件处理器，异常处理与取消都依赖全局兜底。 | 以 MovieListView 为试点，把筛选状态、查询、批量操作、导入流程迁入 ViewModel（CommunityToolkit.Mvvm 已在依赖中）；View 只保留纯 UI 逻辑；服务统一通过构造函数注入。 |
| P1-11 | [AppSettings.cs:12-23](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/AppSettings.cs#L12-L23)、[AppSettings.cs:258-290](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/AppSettings.cs#L258-L290) | `AppSettings` 是 Core 层静态类，直接做文件 I/O 与全局可变状态，被 Data/Tools/Client 广泛读取。它既无法注入、也无法在测试中隔离；属性 setter 带副作用（落盘），导致读取顺序、测试并行、配置热更新都不可控。 | 抽象 `ISettingsStore`（读取快照 + 保存），启动时加载一次并注入；静态门面只保留只读访问或移除；把“保存”从属性 setter 中拆出。 |

---

## 3. P2：可维护性与健壮性

| 编号 | 位置 | 问题与证据 | 建议 |
|---|---|---|---|
| P2-1 | [MovieRepository.cs:122-131](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Repositories/MovieRepository.cs#L122-L131)、[MovieRepository.cs:253-262](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Repositories/MovieRepository.cs#L253-L262)、[MovieListView.xaml.cs:50](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L50) | 关键词搜索对 Title/OriginalTitle/Director/Cast/SearchIndex 做 `ToLower().Contains()`，SQLite 侧是 `lower()` + `instr` 全表扫描，索引不可用；每次输入（350ms 防抖）还要跑 Count + 分页两条相同扫描。库到数千部后输入会明显变慢。 | 引入 FTS5 虚拟表或独立归一化搜索列；Count 与页面查询合并/缓存；对短关键词限制最小长度。 |
| P2-2 | [MovieConfiguration.cs:68-81](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Configurations/MovieConfiguration.cs#L68-L81)、[CachedMovie.cs:41-50](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/CachedMovie.cs#L41-L50) | `Movies` 默认按 `CreatedAt` 排序但该列无索引；`CachedMovies.NormTitle` 只有普通索引，而 `LocalMovieCache.Upsert` 是“先 Any 再 Add”（[LocalMovieCache.cs:75-94](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/MovieApi/LocalMovieCache.cs#L75-L94)），并发导入时存在 TOCTOU，可能写入重复缓存行。 | 为 `CreatedAt` 增加索引；`NormTitle` 建唯一索引并在写入端捕获冲突改为合并。 |
| P2-3 | [MovieDbContext.cs:22-59](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/MovieDbContext.cs#L22-L59)、[CacheDbContext.cs:19-35](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/CacheDbContext.cs#L19-L35) | 所有写操作经进程级 `SemaphoreSlim` 串行；批量写入、备份、后台导入都会排队。UI 线程上的同步 `SaveChanges`（如 [VideoPlayerHost.xaml.cs:987](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/VideoPlayerHost.xaml.cs#L987)）一旦等待写锁，界面直接卡住。项目注释也确认 SQLite provider 的 async 实际同步执行，`await` 并不真正让出 UI 线程。 | 引入单写队列/后台写入服务，UI 只投递命令；对必须同步的短写设置超时；读路径与写路径分离（WAL 已具备）。 |
| P2-4 | [MovieRepository.cs:371-376](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Repositories/MovieRepository.cs#L371-L376) | `SetWatchStatusAsync` 先写 `WatchStatus`、再写 `WatchDate`，两次 `SaveChanges` 两个事务；第二步失败会留下“已看但没有观看日期”的半更新状态。 | 一次桩实体更新同时标脏两列（或提供多列更新重载）。 |
| P2-5 | [ImportExportService.cs:37-41](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L37-L41)、[ImportExportService.cs:226-230](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L226-L230)、[ImportExportService.cs:560-580](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L560-L580) | CSV/Excel/HTML 导出都 `Include(...).ToListAsync()` 全实体，但三种格式都不输出 PosterData；JSON 全量导出还会把 PosterData 以 base64 写入，内存占用成倍放大。JSON 导入无文件大小上限，超大文件可能直接 OOM。 | 导出统一用投影（排除 PosterData）；需要图片时单独打包；导入前校验文件大小/流式解析。 |
| P2-6 | [MovieDetailView.xaml.cs:111-141](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieDetailView.xaml.cs#L111-L141) | 新增影片保存海报时每次 `new HttpClient(...)`，自带 handler、超时 10s，且不读全局代理/Douban Cookie；豆瓣图源可能因此 403。保存仍走 `UpdateAsync` 整实体回写。 | 复用统一图片客户端/HttpClientFactory；保存改为按变更列更新。 |
| P2-7 | [AIChatService.cs:19-37](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/AIChat/AIChatService.cs#L19-L37)、[AIChatService.cs:89-114](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/AIChat/AIChatService.cs#L89-L114)、[AIRecommendationView.xaml.cs:165-181](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/AIRecommendationView.xaml.cs#L165-L181) | 所谓“流式”实际是等完整响应后按 3 字符/15ms 模拟；UI 端 `aiContent += chunk` 是 O(n²) 字符串拼接，并且每个 3 字符块都重建/更新气泡、滚动到底，长回答会明显掉帧。`HttpClient` 在静态构造时读取代理，改代理必须重启；异常文案硬编码中文（“❌ 请求失败…”）。 | 使用真正的 SSE 流式读取；`StringBuilder` + 定时刷新（如 50ms）替代逐块布局；支持 `CancellationToken`；错误文案走 i18n；代理按请求读取配置。 |
| P2-8 | [FolderImportService.cs:64](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/FolderImportService.cs#L64)、[AppSettings.cs:235-244](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/AppSettings.cs#L235-L244) | 手动导入成功后调用 `AppSettings.DeletedFilePaths.Remove(file)` 直接改集合，不落盘；重启后该文件仍在删除黑名单，会被监控再次跳过。同类修复已在 `UnmarkFileDeleted` 注释中说明，但此处漏改。 | 改为调用 `AppSettings.UnmarkFileDeleted(file)`。 |
| P2-9 | [EasyMovie.BackfillRunner/Program.cs:42](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.BackfillRunner/Program.cs#L42)、[EasyMovie.BackfillRunner.csproj:8-10](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.BackfillRunner/EasyMovie.BackfillRunner.csproj#L8-L10) | 独立补全进程的 `MovieDbContext` 只 `UseSqlite(...)`，没有挂 `BusyTimeoutInterceptor`（无 WAL/busy_timeout=3000），与 GUI 并发时更容易直接 “database is locked”。同时项目级 `NoWarn` 屏蔽 CS4014 与多条 CS86xx，新增缺陷不会在编译期暴露。 | 复用统一的 options 工厂（含拦截器）；移除宽泛 `NoWarn`，逐条修复或精确抑制。 |
| P2-10 | [BackupService.cs:17-23](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/BackupService.cs#L17-L23)、[ImportExportService.cs:480-492](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/ImportExport/ImportExportService.cs#L480-L492)、[DatabaseMaintenance.cs:202-207](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/DatabaseMaintenance.cs#L202-L207) | 主库路径在 DbHelper、BackupService、ImportExportService 三处各自拼接，改名/迁移时会漂移；自动备份与手动备份没有互斥，且文件名精确到秒，同一秒并发会互相覆盖目标文件；每次恢复都会生成 `.pre-restore-*` 回滚副本，之后从不清理。 | 统一 `DatabasePaths` 单一来源；备份加进程内锁；回滚副本纳入保留策略（按数量/天数清理）。 |
| P2-11 | [DbHelper.cs:89-119](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/DbHelper.cs#L89-L119)、[DbHelper.cs:209-221](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/DbHelper.cs#L209-L221)、[DbHelper.cs:512-543](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/DbHelper.cs#L512-L543)、[App.xaml.cs:204](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/App.xaml.cs#L204) | 启动初始化链重复：`EnsureRatingSchemaAndBackfill` 已包含“补列 + 回填”，随后又 `EnsureIndexes`、再次 `EnsureMovieColumns`/`EnsureIndexes`，首次路径还在 211 行再次回填；每次启动都要打开多条连接做 PRAGMA。`SeedDefaultTags` 每次启动都执行（第 512 行没有检查 `SeedTagsFlagPath`，只在末尾写文件）。`WarmupAsync()` 在 App 中被调用两次。 | 收敛为一次有序初始化：补列 → 建索引 → 一次性迁移/回填 → 种子数据；种子标签先查 flag；`WarmupAsync` 只调一次。 |
| P2-12 | [EasyMovie.Tests.csproj:13](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tests/EasyMovie.Tests.csproj#L13)、[MovieRepository.cs:351-357](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/Repositories/MovieRepository.cs#L351-L357) | 业务测试大量使用 EF InMemory provider。它不支持事务、`ExecuteUpdate/Delete`，排序/字符串比较/约束语义也与 SQLite 不同；Repository 注释已明确因为 InMemory 限制了实现选型。`MovieListHeadlessTest` 是真实 WPF 冒烟宿主，但 CI 不运行。 | 关键仓储/迁移测试改用 SQLite（共享内存连接）执行真实 SQL；CI 运行 headless 冒烟；InMemory 仅用于纯逻辑测试。 |
| P2-13 | [DbHelper.cs:309-402](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/DbHelper.cs#L309-L402) | schema 依靠 `EnsureCreated` + 手写 `PRAGMA table_info`/`ALTER TABLE`/`CREATE INDEX` 维护，Data 层没有任何 EF Migrations。新增列/索引需要同时改模型、手写 DDL、维护 flag 版本，漏一处就会出现“老库缺列崩溃”或启动重复迁移。 | 引入 EF Core Migrations（或至少集中式 schema 版本表 + 脚本）；把 DbHelper 中的 DDL 迁入 Data 层并可测试。 |
| P2-14 | [StatisticsService.cs:249-256](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/StatisticsService.cs#L249-L256) | 导演/演员平均分用 `x.Text.Contains(person.Name)` 做子串匹配：“张三”会命中“张三丰”，导致 Top 演员的均分被无关影片稀释/抬高，与 Top 计数的精确拆分口径不一致。 | 用与计数相同的分隔符拆分后做精确比较（或预建姓名集合）。 |
| P2-15 | [MovieNewsService.cs:28-158](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/MovieApi/MovieNewsService.cs#L28-L158)、[TmdbApiClient.cs:204-236](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/MovieApi/TmdbApiClient.cs#L204-L236) | 豆瓣/猫眼/百科/TMDB 网页解析由大量正则堆叠而成，同一页面存在 3-4 套 fallback 正则，失败只返回“获取失败”。站点结构一变就会静默降级，且解析逻辑难以单测（目前仅豆瓣解析器有独立测试）。 | 把每个站点的解析器独立成类，保存真实 HTML 样本做契约测试；解析失败上报可诊断原因；逐步优先使用官方/JSON 接口。 |
| P2-16 | [AppSettings.cs:310-337](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/AppSettings.cs#L310-L337) | TMDB/OMDb API Key、豆瓣 Cookie、AI Key 以明文 JSON 存放在 `%LocalAppData%\EasyMovie\settings.json`；同目录日志/备份也未脱敏。 | 至少使用 DPAPI (`ProtectedData`) 加密敏感字段；日志与崩溃转储中屏蔽 Key/Cookie。 |

---

## 4. P3：代码卫生

| 编号 | 位置 | 问题与证据 | 建议 |
|---|---|---|---|
| P3-1 | 全仓 [MainWindow.xaml.cs:109](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/MainWindow.xaml.cs#L109)、[MainWindow.xaml.cs:178](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/MainWindow.xaml.cs#L178) 等 | 238 处 `catch (Exception ex)` 中大量使用同一句“XXX 操作异常”，丢失具体操作、影片 Id、文件路径；另有约 25 处完全吞掉异常。排障只能靠时间点猜。 | 统一异常日志辅助方法，至少带操作名与关键参数；可恢复异常与致命异常分级。 |
| P3-2 | [MovieService.cs:109-115](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/Services/MovieService.cs#L109-L115)、[BackupService.cs:42](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/BackupService.cs#L42)、[StatisticsService.cs:116](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Data/StatisticsService.cs#L116) | 全仓 22 处 `DateTime.Now` 与 `DateTime.UtcNow` 混用：`CreatedAt/UpdatedAt` 存 UTC，`WatchDate/WatchDate.Today` 存本地时间；跨时区或夏令时下“今天/本月/连续天数”统计与排序会出现边界偏差。 | 明确“存储一律 UTC、展示转本地”，或统一本地时间；在模型层固化并在测试中覆盖跨时区场景。 |
| P3-3 | [App.xaml.cs:88-98](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/App.xaml.cs#L88-L98)、[MainWindow.xaml.cs:197-204](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/MainWindow.xaml.cs#L197-L204) | 启动期每个里程碑都同步 `File.AppendAllText`，且导航/预热每页都写一条；启动磁盘 I/O 与 UI 线程耦合，日志目录不可写时还会重复尝试。 | 用内存队列 + 后台批量落盘，或 Serilog 单一通道；启动日志只保留关键节点。 |
| P3-4 | [MovieListView.xaml.cs:1858-1862](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L1858-L1862)、[LocalMovieCache.cs:374-375](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Tools/MovieApi/LocalMovieCache.cs#L374-L375) | 死代码/坏注释：导入流程 `var douban = new DoubanApiClient();` 从未使用；`UpdatePoster` 上方的 XML 文档注释缺少 `<summary>` 起始标签，残留孤立 `/// </summary>`；`StatisticsService` 每次统计都计算 `CategoryStats`（额外一次 GroupBy 查询），但客户端从未消费（仅测试使用）。 | 删除未使用变量与无效计算；修正文档注释；若 `CategoryStats` 无产品用途则移除查询。 |
| P3-5 | [Directory.Build.props:2-9](file:///workspace/EasyMovie-7q4dlmk5/Directory.Build.props#L2-L9) | 全局关闭 `GenerateAssemblyInfo`/`GenerateTargetFrameworkAttribute`，再让 Client.Tests 单独打开；同时用 `DefaultItemExcludes` 排除历史遗留目录。构建配置依赖历史包袱，新增项目容易踩 CS0579/重复编译。 | 默认开启自动程序集特性，仅在确实需要手写 AssemblyInfo 的项目关闭；清理历史目录后移除排除项。 |
| P3-6 | [HttpClientFactory.cs:53-69](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Core/HttpClientFactory.cs#L53-L69)、[MainWindow.xaml.cs:112-138](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/MainWindow.xaml.cs#L112-L138)、[MovieListView.xaml.cs:803](file:///workspace/EasyMovie-7q4dlmk5/EasyMovie.Client/Views/MovieListView.xaml.cs#L803) | 共享 HttpClient 按 key 缓存，但 key 变化时旧实例从不 Dispose；主窗口图片客户端懒加载无锁，可能并发创建多个；列表静态图片客户端在类型初始化时读取代理，之后改代理不生效。 | 缓存淘汰时 Dispose 旧 client；图片客户端统一到 HttpClientFactory；用 `Lazy<T>`/锁保证只建一次。 |

---

## 5. 建议实施顺序

**批次 A：数据安全（P0，先做）**

1. 给文件夹监控加“导入中/失败退避”状态机，修 P0-1。
2. 全量恢复保留观影日志映射，修 P0-2；CSV/JSON 导入共用去重与真实计数，修 P0-3。
3. 设置写入改为防抖 + 加锁 + 原子替换，修 P0-4。
4. 把 View 的长期 `DbContext` 改为短生命周期/工厂，修 P0-5。

**批次 B：热路径性能（P1）**

1. 收藏/状态/详情/文件夹导入全部改定点更新（P1-1、P1-3）。
2. 文件夹导入批量写 + 单次刷新；批量抓取打通分页（P1-3、P1-4）。
3. 关系图窄投影 + 后台布局（P1-6）；监控轮询降频/增量（P1-5）。

**批次 C：架构与 i18n（P1）**

1. 抽 `ISettingsStore`，移除静态副作用（P1-11）。
2. MovieListView 迁移到 ViewModel + 命令，服务构造注入（P1-10）。
3. 推荐理由结构化 + i18n 审计扩到 Core/Tools（P1-8）。

**批次 D：工程门禁（P1）**

1. CI 增加全解决方案构建、两个测试项目、headless 冒烟（P1-9）。
2. 关键仓储测试切 SQLite（P2-12）。

**验收建议**：每项修复至少配一个可自动执行的回归用例；涉及 SQL 的用真实 SQLite 临时库；性能项记录修复前后的查询次数/耗时（仓库已有 Benchmark 测试可复用）。

---

## 6. 本次未做的事

- 未修改任何源码、配置或测试；
- 未执行构建/测试（Linux 沙箱无 dotnet/WPF）；
- 未联网核对 GitHub 最新提交，分析基线为工作区当前 `c89516f`；
- 未对第三方站点（豆瓣/TMDB/猫眼）做在线抓取验证，解析相关结论均为静态判断。
