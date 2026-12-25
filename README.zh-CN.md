# 🎬 EasyMovie

> **不装 NAS、不折腾 Docker，解压即用的 Windows 本地电影库** —— 扫描硬盘，自动刮削豆瓣等元数据，海报墙浏览，内置 VLC 播放。

[![Release](https://img.shields.io/github/v/release/cqdoctor/EasyMovie?label=Latest)](https://github.com/cqdoctor/EasyMovie/releases/latest)
[![License](https://img.shields.io/badge/License-MIT-green)](LICENSE)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)
![WPF](https://img.shields.io/badge/WPF-Material_Design_5.2-68217A)
![SQLite](https://img.shields.io/badge/SQLite-EF_Core_9-003B57?logo=sqlite)
![Player](https://img.shields.io/badge/Player-LibVLCSharp_3.9.3-orange)
![Tests](https://img.shields.io/badge/Tests-CI-brightgreen)

简体中文 | [English](README.md)

<p align="center">
  <img src="screenshot.png" alt="EasyMovie 主界面" width="85%" />
</p>

<!-- 录制 30–60 秒演示 GIF 后放在 docs/demo.gif，并替换上面这张静态截图 -->

## 📥 下载（30 秒上手）

1. 前往 [Releases](https://github.com/cqdoctor/EasyMovie/releases/latest) 下载 `EasyMovie-win-x64.zip`（Windows 10/11 x64，约 160MB，已内置 libvlc 与 .NET 运行时，免安装）
2. 解压，双击 `EasyMovie.Client.exe`
3. 点「导入文件夹」，选中你的电影目录，等待自动匹配元数据

## ✨ 为什么选 EasyMovie

| 你想要的 | EasyMovie |
|---|---|
| 解压即用，不装服务端 / 数据库 / Docker | ✅ 单个 zip，便携版 |
| 国内电影信息齐全 | ✅ 豆瓣 / 猫眼 / 1905 / 百度百科 + TMDB / OMDb，六源链式匹配，离线缓存优先 |
| 管完还能直接看 | ✅ 内置 VLC：硬解、字幕音轨切换、A-B 循环、倍速、逐帧 |
| 记得住看过什么 | ✅ 观影日历、GitHub 风格热力图、年度统计、影人协作关系图 |
| 找片不靠翻文件夹 | ✅ 海报墙 / 合集 / 拼音搜索 / 可保存的高级筛选 |
| 数据在自己手里 | ✅ 本地 SQLite，无账号、无遥测，CSV / JSON 随时导出 |
| 想改想审 | ✅ MIT 开源，中英双语，三套皮肤，750+ 自动化测试 |

**它不适合谁**：需要手机 / 电视多端远程播放、管理电视剧、自动订阅下载的用户——这些场景 [Plex](https://www.plex.tv/)、[Jellyfin](https://jellyfin.org/) 更合适。EasyMovie 只做一件事：让 Windows 本地片库变得好用。

## ✨ 功能特性

### 🏠 数据概览
- 启动首页：最近添加 / 最近观看 / 收藏 / 常看导演
- 点卡片直接跳详情或开始播放

### 🎬 电影库管理
- **四种视图** —— 表格 / 卡片 / 海报墙 / 合集
- **快捷筛选** —— 全部 / 收藏 / 待看 一键切换
- **搜索与过滤** —— 全文搜索 + 高级过滤（分类 / 年份 / 评分 / 状态 / 收藏 / 标签，支持 AND-OR）
- **拼音搜索** —— 中文全拼或首字母
- **可复用的过滤预设** —— 保存与加载过滤组合，旧版预设加载时自动归一化
- **批量编辑** —— 多选后一次性改分类 / 状态 / 评分 / 收藏
- **排序与分页** —— 多字段排序，首页 / 末页 / 跳转
- **文件缺失提示** —— 本地文件丢失时播放键禁用并给出提示
- **秒开首屏** —— 首页立即渲染，筛选数据后台初始化

### 🎥 播放器
- **内嵌播放** —— LibVLCSharp 播放器嵌在主窗口内，控制浮层叠加其上
- **硬解** —— 默认 `d3d11va`（规避 `dxva2` 白块问题），可切软件解码
- **轨道切换** —— 字幕 / 音轨列表读媒体轨道信息，不受播放状态影响
- **A–B 循环** —— 标记 A 点 / B 点循环该片段
- **音画同步** —— 音频与字幕延迟微调
- **画面调节** —— 亮度 / 对比度 / 饱和度 / 色相 / 伽马
- **倍速与逐帧** —— 多档倍速 + 单帧步进
- **截图 / 全屏 / 迷你模式** —— 退出全屏自动还原主窗口装饰

### 📁 分类与标签
- 多级分类树，无限嵌套
- 自定义颜色标签，多对多关联
- 分类与标签在同一页管理
- 抓取元数据时按国家自动归类

### 🎞️ 电影合集
- 创建 / 编辑 / 删除合集（"漫威宇宙""哈利波特系列"…）
- 合集内海报墙，带播放与详情按钮
- 增删成员、支持拼音搜索、显式排序

### ⭐ 评分与记录
- 1–10 评分、观看状态（未看 / 想看 / 已看）、笔记、收藏
- 列表内点状态文字即可循环切换
- 播放即标记已看并生成观影日志
- 重复影片检测，一键清理

### 📅 观影日历
- 按月浏览观影记录，今天高亮
- 播放或标记已看时自动写日志
- 格子显示片名，悬停看评分

### 📊 统计分析
- 总览卡片：总数 / 已看 / 想看 / 未看 / 评分 / 收藏 / 总时长
- 评分分布、年度趋势、月度观看数、导演与演员排行、国家分布、片长分布
- **外部评分回填** —— 个人评分缺失时使用本地缓存的外部评分（豆瓣 / TMDB），全离线、零网络

### 🔗 影人关系
- 导演–演员协作关系图
- 点人物节点高亮其所有连线并列出合作影片
- 任意两人之间的最短合作路径

### 📰 电影资讯
- 来自公开源的热门条目，本地缓存
- 一键抓取该条目的详情并入库

### 🤖 AI 推荐
- 基于你自己片库画像（类型、导演、标签、评分）的多轮对话
- 预设 OpenAI / DeepSeek / 智谱 GLM / 通义千问 / 文心一言 / Moonshot / 豆包 / Ollama，以及任意 OpenAI 兼容端点
- API Key、Endpoint、模型名在设置里配置，支持一键连通性测试
- 流式回复，逐字出现

### 🔥 观影热力图
- GitHub 风格 53 × 7 矩阵，随明暗主题自适应
- 悬停显示日期与当天所看影片
- 连续天数 / 总观看 / 单日最多卡片，Top 10 活跃日列表

### 📦 数据管理
- CSV / JSON 导入导出，整库备份与还原
- 目录导入：扫描本地视频文件并匹配元数据
- 定时自动备份，历史可浏览（还原或删除）
- 手动备份与"打开备份目录"快捷入口

### 🌐 多源元数据
- **链路式数据源** —— 豆瓣 / TMDB / OMDb / 1905 / 猫眼 / 百度百科 依次尝试，各源带守卫（半开熔断、冷却、代理重试）
- **离线缓存优先** —— 命中 `cache.db` 就不走网络，这是被限流时还能用的关键
- **海报下载** 并缓存到 `%LocalAppData%/EasyMovie/Posters`
- **单一清洗汇合点** —— JS 模板变量、无效名称标签、HTML 统一在一处剥掉再落库
- **片名匹配** —— 候选排序 + 年份容差 + 元数据重合佐证，拒绝原因写日志便于复核

### ⌨️ 键盘快捷键
- 播放器与片库动作均可绑定，点击录制、冲突检测
- 本地持久化，重启后仍生效
- 默认覆盖搜索 / 添加 / 删除 / 刷新 / 切换视图以及整套播放控制

### 🎨 界面与体验
- 三套可切换皮肤，全部集中在 `Themes/SkinCatalog.cs`，新增皮肤不用改界面代码：
  - **A · 玻璃柔光（Glass）** —— 紫蓝柔光底、半透明卡片、数值渐变
  - **B · Bento 强调（Bento）** —— 暖白底、纯白大圆角卡片、电光蓝/珊瑚强调与顶部蓝条
  - **C · 暖白极简（Warm）** —— 暖白底、鼠尾草绿/陶土强调、衬线标题、无阴影
- 列表行与滚动条同样走皮肤令牌（`RowBackground` / `RowHover` / `RowSelected`，`ScrollBarThumb` / `ScrollBarThumbHover` / `ScrollBarWidth`），换肤时表格与滚动条一起重绘；图表系列色与标签色板保留硬编码，`acceptance/theme-audit.js` 会在品牌色重新混进外壳时失败
- 标题栏识别色取自当前皮肤，文字色按对比度自动取黑或白；原标题栏与侧栏 logo 图片已删除，不再残留旧品牌素材
- **中英双语界面**，切换即时生效、无需重启
- 折叠式导航分组，Material Design 对话框替代系统 MessageBox
- 出错时给出本地化的提示，并指向 `logs/crash.log` 看细节

## 🌏 本地化

界面已全量本地化，XAML 与代码隐藏里没有硬编码文案。

| 组成 | 位置 |
|---|---|
| 词典 | `EasyMovie.Client/Strings/Strings.zh-CN.xaml` 与 `Strings.en-US.xaml`（各 749 条，键集完全一致） |
| 取词 | XAML 用 `{DynamicResource 键}`，代码用 `LanguageManager.GetString("键")` |
| 格式串 | 含 `{0}` 的键只能由代码 `string.Format` 使用——在 XAML 里引用会抛 `FormatException` |

三道守卫保证它不会悄悄退化，因为缺键在设计上是静默的（`DynamicResource` 只是什么都不画）：

1. `LanguageManager.GetString` 取词失败时退化为键名而不是抛异常，单条坏数据不能带崩程序；
2. `ValidateDictionary` 启动时把每条都实例化一遍，坏键在 `logs/startup.log` 里点名；
3. `MovieListHeadlessTest` 逐条实例化两套词典，再真把界面切成 `en-US` 遍历控件树，残留中文即失败。`acceptance/i18n-audit.js` 负责静态那一半：统计硬编码中文，并校验所有被引用的键在两套词典里都存在（有缺口即 `exitCode=1`）。视觉那一半由 `acceptance/theme-audit.js` 负责：外壳里出现写死的品牌色即失败，图表系列色与标签色板走白名单。

本地检查流程（两次审计都必须干净）：`node acceptance/i18n-audit.js && node acceptance/theme-audit.js`；发布工作流也会先运行 theme-audit。

新增语言只需两件事：复制一份词典，再在设置的语言切换里加一项。

## 🛠️ 技术栈

| 层 | 技术 |
|---|---|
| UI | WPF + MaterialDesignInXamlToolkit 5.2 |
| MVVM | CommunityToolkit.Mvvm 8.4 |
| 播放 | LibVLCSharp.WPF 3.9.3（VLC 核心） |
| 数据库 | SQLite + EF Core 9（code-first，幂等手写迁移） |
| CSV | CsvHelper 33 |
| 日志 | Serilog 4.2 |
| 测试 | xUnit + Moq + FluentAssertions（数量以 `dotnet test` 输出为准） |

## 📁 项目结构

```
EasyMovie/
├── EasyMovie.Client/       # WPF 桌面客户端
│   ├── Views/              # 片库 / 详情 / 播放 / 分类 / 统计 / 日历 / 关系 / 资讯 / AI / 热力图 / 设置
│   ├── ViewModels/         # 视图模型（CommunityToolkit.Mvvm）
│   ├── Strings/            # 语言词典（zh-CN / en-US）
│   ├── Converters/         # 值转换器
│   └── Helpers/            # UiDefer、海报缓存等 UI 线程辅助
├── EasyMovie.Core/         # 纯业务层，不依赖 WPF，可单测
│   ├── Models/             # Movie、Category、Tag、SavedFilter、MovieFilterState …
│   ├── Helpers/            # MovieQueryBuilder / TextCleaner / MovieTitleMatcher / SavedFilterMapper
│   ├── Interfaces/         # 服务契约
│   └── Services/           # 业务逻辑
├── EasyMovie.Data/         # 数据访问
│   ├── Repositories/       # 仓储实现（窄投影读取、桩实体定点写入）
│   ├── StatisticsService / CollectionService / WatchLogService
│   ├── RatingBackfill / MovieBootstrapService / AiLibrarySummaryService
│   └── DbHelper            # 幂等的建表与索引初始化
├── EasyMovie.Tools/        # 外部集成
│   ├── ImportExport/       # CSV / JSON 导入导出
│   ├── MovieApi/           # 豆瓣 / TMDB / OMDb / 1905 / 猫眼 / 百度百科 客户端 + 本地缓存
│   └── AIChat/             # 大模型客户端（OpenAI 兼容，流式）
├── EasyMovie.Tests/        # Core 与数据层测试
├── EasyMovie.Client.Tests/ # 客户端测试，STA + UseWPF
├── EasyMovie.BackfillRunner/ # 独立的评分/元数据回填命令行
├── MovieListHeadlessTest/  # 无头宿主：实例化真实视图，驱动加载/翻页/切视图，并守卫本地化
└── acceptance/             # 审计工具（本地化扫描、快照与对比脚本）
```

## 🚀 编译与运行

```bash
# 还原
dotnet restore EasyMovie.sln

# 编译
dotnet build EasyMovie.sln -c Debug

# 运行
dotnet run --project EasyMovie.Client/EasyMovie.Client.csproj

# 测试
dotnet test EasyMovie.Tests/EasyMovie.Tests.csproj
dotnet test EasyMovie.Client.Tests/EasyMovie.Client.Tests.csproj

# 无头 UI 回归 + 本地化守卫
MovieListHeadlessTest/bin/Debug/net10.0-windows/MovieListHeadlessTest.exe

# 免安装发布（目标机需装 .NET 10 Desktop Runtime）
dotnet publish EasyMovie.Client/EasyMovie.Client.csproj -c Release -r win-x64 --no-self-contained

# 自包含发布（连运行时一起打包，目标机什么都不用装）
dotnet publish EasyMovie.Client/EasyMovie.Client.csproj -c Release -r win-x64 --self-contained
```

### 环境要求

- .NET 10 SDK
- Windows 10 / 11（x64）

### 本地自动同步（Windows）

`scripts/local-sync/` 让本机开发副本自动拉取、编译并重启客户端，不会执行 `git push`，也不改业务代码；默认跟踪 `main`，可用 `EASYMOVIE_DEV_BRANCH` 覆盖。完整流程见 [scripts/local-sync/README.md](scripts/local-sync/README.md)。在 PowerShell 7 中一次性安装：

```powershell
irm https://raw.githubusercontent.com/cqdoctor/EasyMovie/main/scripts/local-sync/setup.ps1 | iex
```

### 诊断开关

| 开关 | 作用 |
|---|---|
| `--navbench` | 把每个页面的导航耗时写进 `logs/startup.log`（`[导航]` 行） |
| `--probe-lang` | 只解析语言词典然后退出，用于在不创建窗口的情况下诊断资源加载 |
| `--selftest <n>` | 按脚本驱动播放器，配合截图做验收 |

## 📋 开发进度

| 阶段 | 内容 | 状态 |
|---|---|---|
| 1 | 项目骨架 + 数据层 | ✅ |
| 2 | 片库界面、搜索与过滤 | ✅ |
| 3 | 分类 / 标签、评分与收藏 | ✅ |
| 4 | 统计面板与多张图表 | ✅ |
| 5 | 导入 / 导出、备份与还原 | ✅ |
| 6 | 多源元数据接入 | ✅ |
| 7 | 主题 / 设置 / 日志 / 打包 | ✅ |
| 8 | 更名为 EasyMovie | ✅ |
| 9 | 中英双语（i18n） | ✅ |
| 10 | 高级过滤 + 过滤预设 | ✅ |
| 11 | 批量编辑 + 重复检测 | ✅ |
| 12 | 可配置快捷键 | ✅ |
| 13 | 合集管理 | ✅ |
| 14 | 观影日历、快捷筛选、状态简化 | ✅ |
| 15 | 首页、电影资讯、影人关系图 | ✅ |
| 16 | 分页增强 + 首屏秒开 | ✅ |
| 17 | 观影热力图 + AI 推荐（多供应商） | ✅ |
| 18 | 统计页外部评分回填（本地、零网络） | ✅ |
| 19 | 片库逻辑下沉 Core + 无头回归宿主 | ✅ |
| 20 | 播放器收敛（去掉多余的回退窗口） | ✅ |
| 21 | 启动性能：可见性刷新后置、窄投影、海报缓存预热 | ✅ |
| 22 | 本地化收口：硬编码清零，运行时与静态双守卫 | ✅ |
| 23 | 数据安全：桩实体写入守卫、单列更新测试 | ✅ |

## 📄 许可证

MIT License

> 💡 如果这个项目对你有用，欢迎点个 Star ⭐
