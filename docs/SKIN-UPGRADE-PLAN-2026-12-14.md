# EasyMovie 皮肤/主题升级方案（第一版）

> 方案日期：2026-12-14
> 代码基线：`main`（c89516f）
> 评估对象：远端 `feature/watch-reliability-relation-query`（db6412a，9 个主题相关提交）
> 本文件性质：**方案，不含代码改动**
> 验证环境：当前 Linux 沙箱可跑 `node acceptance/theme-audit.js` 等静态检查；WPF 编译、真实渲染需 Windows。

---

## 1. 结论摘要

1. 现有「皮肤」只改了标题栏和滚动条（滚动条还是死代码），主题主色靠 MDIX 枚举切换，内容区大量写死品牌紫与高饱和渐变，因此观感“初级、不统一”。
2. 远端分支的方向是对的：**统一语义色、去掉彩虹渐变、皮肤目录化、明暗可切换**；代码整体可复用，但它把「自定义主色 / 海报取色 / 主题分享」三个新功能混在一起，超出本次范围，且对 MDIX 明暗机制有一个需要复核的判断。
3. 建议第一版只做 **P0：4 套皮肤 × 明暗三态 + 语义色落地 + 17 张统计卡统一 + 回归防线**；海报取色、任意 HEX、主题 JSON 分享留到后续版本。

---

## 2. 现状盘点

### 2.1 现有实现链路

| 环节 | 位置 | 实际行为 |
|---|---|---|
| 初始主题 | `EasyMovie.Client/App.xaml:11-13` | `BundledTheme BaseTheme="Dark" PrimaryColor="DeepPurple" SecondaryColor="Lime"` |
| 明暗切换 | `EasyMovie.Client/App.xaml.cs:390-418` | 切 `BundledTheme.BaseTheme`，再调 `LoadSkin` |
| 皮肤加载 | `EasyMovie.Client/App.xaml.cs:468-501` | 合并 `Themes/Skin.{Name}.xaml` 的刷子；按皮肤名映射 MDIX 主/次色枚举 |
| 皮肤文件 | `EasyMovie.Client/Themes/Skin.Dark/Light/Ocean/Forest/Sunset.xaml` | 每个文件仅 4 个刷子：滚动条 2 个 + 标题栏 2 个 |
| 皮肤选择 UI | `EasyMovie.Client/Views/SettingsView.xaml:19-33`、`SettingsView.xaml.cs:52-70` | 5 个写死按钮，选中态用 `Opacity 0.5` 表示 |
| 主题枚举 | `EasyMovie.Core/AppSettings.cs:25-62,341` | `Theme` 默认 `System`；`SkinName` 独立存储 |

### 2.2 问题清单

| # | 问题 | 证据 | 用户可感知影响 | 优先级 |
|---|---|---|---|---|
| S1 | 皮肤只换标题栏，不换界面 | 5 个 `Skin.*.xaml` 各 4 行；全项目仅 `MainWindow.xaml:53-73` 引用 `Skin.TitleBar*` | 点「蓝海/森林/日落」只有窗口顶栏变色，像“没生效” | P0 |
| S2 | 滚动条皮肤刷子是死代码 | `SkinBase.xaml:9-10` 与 5 套皮肤同名刷子，全项目零消费 | 维护误导，皮肤文件显得“很空” | P0（清理） |
| S3 | 明暗被伪装成皮肤 | `Skin.Dark.xaml` / `Skin.Light.xaml` 与主题按钮语义重叠；主界面没有明暗选择入口（`Settings_Theme*` 文案存在但未使用，`Strings.zh-CN.xaml:200-203`） | 用户分不清“暗夜/亮白”和“深浅色”，也无法强制明暗 | P0 |
| S4 | 标题栏与内容区可能脱节 | 皮肤名独立于 `Theme`：例如亮白皮肤 + 系统深色 → 白标题栏 + 深内容 | 像是两套 UI 拼在一起 | P0 |
| S5 | 界面外壳写死品牌紫 | 现有审计脚本命中 **22 处**（统计页 12、首页 2、关系页 3、播放器 1、设置页 2 等），全项目 `MaterialDesign.Brush.Primary` 引用数为 **0** | 换肤只影响 MDIX 控件，图标/柱条/图例保持紫色 | P0 |
| S6 | 两套紫色并存 | MDIX `DeepPurple` 的 PrimaryMid 为 `#673AB7`，而外壳手写 `#7C4DFF`（DeepPurple A200） | 同一屏出现两种紫，观感“脏” | P0 |
| S7 | 统计卡是高饱和渐变 + 彩色投影 | 首页 5 张（`DashboardView.xaml:59-112`）、统计页 8 张（`StatisticsView.xaml:17-166`）、热力图 4 张（`WatchHeatmapView.xaml.cs:199-226`），共 17 张；全项目 48 处渐变/阴影 | 典型的“彩虹糖”后台风，和 MDIX 卡片风格冲突 | P0 |
| S8 | 选中态不可读 | `SettingsView.xaml.cs` 用透明度 0.5 表示未选中；暗夜/亮白两个色块都是 `#7C4DFF` | 看不出当前皮肤，也看不出颜色差异 | P0 |
| S9 | 新增皮肤要改界面代码 | 5 个 `x:Name` 按钮 + 5 行 `Opacity` 判断写死在 `SettingsView` | 无法扩展，皮肤越多越乱 | P0 |
| S10 | 代码生成的控件是“颜色快照” | 热力图格子、首页类型柱条、关系图节点/连线在 code-behind 里写死 `Color.FromRgb`；换肤后需重建页面才更新 | 换肤后部分区域仍是旧色 | P1 |
| S11 | 浅色主题未做可读性验收 | 关系图节点 `#3C3C3C` + 白字、图例 `#C0303030/#DDDDDD/#BBBBBB`、列表页 code-behind 深色兜底（`MovieListView.xaml.cs:631-641`）、详情页金色 `#FFD700` | 浅色下关系图呈“暗色孤岛”，局部对比失衡 | P1 |
| S12 | 无主题回归防线 | `main` 无主题测试、无审计脚本、无截图基线；明暗是否真正生效只能肉眼判断 | 每次改皮肤都可能悄悄破坏另一套主题 | P0 |

> 说明：播放器覆盖层（`PlayerOverlayWindow.xaml`）的深色是播放场景的有意设计，不作为缺陷；本方案不为它换浅色。

### 2.3 量化证据（当前 main）

- `node acceptance/theme-audit.js`（脚本取自远端分支，仅本地临时运行，未入库）：**外壳硬编码品牌紫 22 处**，白名单数据色 8 处，退出码 1。
- 品牌紫家族字面量（`#7C4DFF/#B388FF/#9C27B0/#E8E0F7/#F3E5F5`）在 `EasyMovie.Client` 中 30 处。
- 主题主/次色语义刷子引用：**0 处**。
- 现有「皮肤」净代码量：5 个 XAML 共 40 行，其中 10 行是死刷子。

---

## 3. 远端分支评估

分支 `feature/watch-reliability-relation-query` 相对 main 为 9 个提交、0 个落后提交，改动集中在主题（33 个文件，+2035/−376），可整体作为参考实现。

### 3.1 逐项复用判断

| 分支产物 | 判断 | 处理建议 |
|---|---|---|
| `Themes/SkinCatalog.cs`（皮肤目录 + 选中态） | **复用骨架** | 保留“目录驱动 UI”的结构；模型需改：删除 Dark/Light 两个伪皮肤、标题栏改为显式明暗两套、补默认值 |
| `Themes/SkinPalette.cs`（code-behind 取色） | **保留但收缩** | 只保留确实需要的 Color 快照；能走 `DynamicResource` 的一律不走它 |
| `Themes/Skin.*.xaml` 删除、`SkinBase` 清理 | **直接复用** | 死刷子确认零引用，删除合理 |
| `App.xaml.cs` 的 `LoadSkin` 重写 | **部分复用，前提需复核** | 标题栏派生、色资源发布（`Skin.PrimaryColor` 等）可复用；**不建议**以“BaseTheme 赋值无效”为前提整段替换（见 3.2） |
| `Controls/StatCard.xaml(.cs)` | **复用，需修 3 处** | 数值用 `PrimaryLight` 在浅色下对比不足；绑定走“隐藏 TextBlock 桥接”偏脆；轨道色 `#26808080` 应提为资源 |
| `SettingsView` 外观区（明暗三态 + `ItemsControl` 色板） | **复用结构，剔除 P2** | 保留三态按钮、色板列表、选中描边；删除自定义主色、海报开关、导入导出 |
| 首页/统计/热力图统计卡替换 | **直接复用** | 17 张卡统一为中性卡；与现有 `SkinBase.xaml:27` 的 `StatCardStyle` 意图一致（该样式一直未被使用） |
| 统计页柱条/图例/轨道改语义色 | **直接复用** | 评分分布、年度趋势、导演/演员排行、图例方块全部走主/次色 + 中性轨道 |
| 关系页图标/图例、播放器“继续播放”按钮改主色 | **直接复用** | 仅 4 处小改，风险低 |
| `Converters.LocalizeConverter` | **直接复用** | 色板文案键解析需要它，10 行 |
| `Strings` 新增 16 键 | **只取所需** | 明暗 3 键 main 已有；只需补“默认皮肤”等 1-2 个键，其余属 P2 |
| `acceptance/theme-audit.js` | **直接复用并扩展** | 可在 Linux/CI 跑，是本次最划算的防线；需把“非品牌紫的残余硬编码”也纳入（分阶段） |
| `MovieListHeadlessTest/SkinShotCapture.cs` | **复用为验收工具** | 仅存在于测试程序，输出“主题 × 皮肤”截图，不污染产品代码 |
| `MovieListHeadlessTest/Program.cs`（+370 行主题守卫） | **不整段复用** | 建议下沉到 `EasyMovie.Client.Tests`（Windows），避免把无头测试程序变成大杂烩 |
| `MainWindow` 的 `--ui-shot` / `--detail-shot`（+180 行） | **第一版不做** | 属生产代码里的诊断钩子；截图用测试程序的 `SkinShotCapture` 即可 |
| 海报取色 + 模糊铺底（`PosterAccentExtractor`、`SetContextAccent`、详情背景层） | **P2，不进第一版** | 是独立新功能（取色、可读性、退出恢复），与“皮肤升级”不是同一件事 |
| 自定义 `#RRGGBB` 主色 | **P2，不进第一版** | 需求未提；且需要 PaletteHelper 路径与输入校验，单独排期更稳 |
| 主题 JSON 导入导出（`ThemeProfile` + 校验） | **P2，不进第一版** | 需求未提；实现质量不错，可原样留到后续 |
| 明暗/皮肤设置的迁移 | **需补做** | 分支没有处理历史 `SkinName="Dark"/"Light"` 与空值 |

### 3.2 需要纠正的三个判断

1. **“`BundledTheme.BaseTheme` 赋值无效”不成立于 MDIX 5.2.0 源码。**
   `BundledTheme.BaseTheme` 的 setter 会调用 `SetTheme()`，进而 `ResourceDictionary.SetTheme(theme)` 重写 `MaterialDesign.Brush.*` 与 `MaterialDesignPaper` 等资源，并触发 `ThemeManager.OnThemeChange`。
   因此现有 `ApplyTheme` 的写法在机制上应当生效；分支的守卫结论更可能是测量方式/字典来源问题。
   **第一版处理**：先在 Windows 用同一探针实测；若现有路径生效，保留 `BundledTheme` 枚举切换，只补皮肤色；PaletteHelper 仅作为 P2（任意 HEX）的技术路径，不作为第一版前置改造。
2. **Dark/Light 不应继续作为“皮肤”。**
   分支把明暗按钮加进来了，却仍保留“暗夜紫/亮白”两张皮肤卡，语义重叠，且 `SkinCatalog.Get("")` 固定回退第一项（Dark），浅色系统默认会高亮“暗夜紫”。
   **第一版处理**：皮肤 = 色板（默认紫/蓝海/森林/日落），明暗 = 主题（随系统/深色/浅色），两者正交。
3. **统计卡数值色不能直接用 `PrimaryLight`。**
   `StatCard.xaml` 用 `Skin.PrimaryLightColor` 画数值，深色下好看，浅色下（如 `#B388FF` 于白底）对比不足。
   **第一版处理**：新增按明暗计算的 `Skin.ValueBrush`（深色用 PrimaryLight，浅色用 PrimaryDark），避免为每套皮肤再手填一对颜色。

---

## 4. 主推视觉方向

### 4.1 主推：中性底 + 单一主色强调 + 标题栏识别色

一句话：**换肤 = 换一个强调色和一条标题栏，不是换一屏彩虹。**

- **内容区**：背景、卡片、描边、正文、次要文字全部使用 MDIX 语义令牌（`MaterialDesignPaper`、`MaterialDesignCardBackground`、`MaterialDesignDivider`、`MaterialDesignBody`、`MaterialDesignHintForeground`），不为皮肤单独定义表面色。
- **强调色**：主色只出现在「选中态、关键数值、主系列柱条、图标、主按钮」；次色只用于二级标识（导演/多跳关系、次要图例）。同一屏强调色不超过两种。
- **卡片**：统一中性卡（圆角 10、内边距 14/12、1px `MaterialDesignDivider` 描边），数值用 `Skin.ValueBrush`，标签用 `MaterialDesignHintForeground`；取消彩色渐变与彩色投影。
- **标题栏**：作为皮肤的识别位，每套皮肤给出「深色主题版 / 浅色主题版」两组底色与文字色，不做亮度猜测。
- **图表**：轨道统一为 `Skin.TrackBrush`（半透明中性），主系列用主色，数据系列色（类型分布、标签色板）继续保留——这是数据而不是皮肤。

**不做什么**：不改字体、字号层级、布局、间距体系、动效与图标；不新增自定义控件模板。第一版只统一“颜色与卡片的表达方式”。

### 4.2 备选：海报氛围（P2）

即分支里的“海报取色 + 模糊铺底 + 标题栏跟随”：进入详情/播放时用海报主色临时装扮界面，退出恢复。
视觉更“影院感”，但需要取色归一化、可读性保护、退出恢复与开关，属于独立功能。**建议在皮肤底座稳定后单独立项**，不放进第一版。

---

## 5. 主题与配色范围

### 5.1 主题模式（3 态）

| 模式 | 行为 |
|---|---|
| 随系统 | 读 Windows `AppsUseLightTheme`，系统变化时实时切换（现有逻辑保留） |
| 深色 | 强制 MDIX Dark |
| 浅色 | 强制 MDIX Light |

### 5.2 皮肤色板（4 套）

| 皮肤 | 主色 PrimaryMid | 次色 | 深色主题标题栏 / 文字 | 浅色主题标题栏 / 文字 |
|---|---|---|---|---|
| 默认紫 | `#673AB7`（DeepPurple） | `#9C27B0`（Purple） | `#311B92` / `#FFFFFF` | `#EDE7F6` / `#311B92` |
| 蓝海 | `#03A9F4`（LightBlue） | `#00BCD4`（Cyan） | `#01579B` / `#FFFFFF` | `#E1F5FE` / `#01579B` |
| 森林 | `#4CAF50`（Green） | `#8BC34A`（LightGreen） | `#1B5E20` / `#FFFFFF` | `#E8F5E9` / `#1B5E20` |
| 日落 | `#FF9800`（Orange） | `#FFC107`（Amber） | `#E65100` / `#FFFFFF` | `#FFF3E0` / `#E65100` |

说明：
- 主/次色直接取 MDIX 枚举色，避免再出现 `#673AB7` 与 `#7C4DFF` 两套紫。
- 标题栏每套皮肤 4 个值（明暗各一组），全部为 MDIX 同色系深/浅调，文字色固定高对比，不再做亮度乘法。
- 删除“暗夜紫/亮白”两个皮肤项；语言键同步删除或改为“默认紫”，中英两份词典保持一致。

### 5.3 语义令牌清单

| 令牌 | 来源 | 用途 |
|---|---|---|
| `MaterialDesign.Brush.Primary` / `.Primary.Light` / `.Primary.Dark` | MDIX 运行时 | 主色：选中、主按钮、图标、主系列 |
| `MaterialDesign.Brush.Secondary` / `.Light` / `.Dark` | MDIX 运行时 | 次色：二级标识 |
| `MaterialDesignPaper` / `MaterialDesignCardBackground` / `MaterialDesignDivider` / `MaterialDesignBody` / `MaterialDesignHintForeground` | MDIX | 表面与文字 |
| `Skin.TitleBarBrush` / `Skin.TitleBarTextBrush` | `LoadSkin` 写入 | 自定义标题栏 |
| `Skin.ValueBrush` | `LoadSkin` 写入（按明暗） | 统计卡数值 |
| `Skin.TrackBrush` | `LoadSkin` 写入（按明暗） | 柱条轨道、进度槽 |
| `Skin.PrimaryColor` / `Skin.SecondaryColor`（Color） | `LoadSkin` 写入 | 仅 code-behind 必须取色时使用 |

### 5.4 明确不纳入第一版的配色项

- 用户自定义任意 `#RRGGBB` 主色。
- 海报主色联动与模糊海报背景。
- 主题 JSON 导入/导出与分享。
- 播放器覆盖层的浅色化（保持影院深色）。
- 图表数据系列色、分类/标签可选色板（属于数据，继续硬编码并在审计白名单内）。

---

## 6. 涉及的界面与控件

| 界面 | 控件/位置 | 现状 | 第一版目标 |
|---|---|---|---|
| 设置页 · 外观 | `SettingsView.xaml:14-36` | 5 个 `MaterialDesignRaisedButton` + 透明度过期态，色块写死 | 明暗三态按钮（`MaterialDesignRaisedButton`，选中用 2px 描边）＋ 4 张皮肤卡（`ItemsControl` + `WrapPanel`，色块 `SwatchBrush`，选中描边） |
| 主窗口 | 标题栏、导航、详情面板 | 标题栏刷子已有；详情金色写死 | 标题栏按皮肤×明暗取色；其余只做语义令牌核对，不改布局 |
| 首页 | 5 张统计卡（`DashboardView.xaml:59-112`） | 4 色渐变 + 彩色投影 | `StatCard` 中性卡 + `Skin.ValueBrush`；卡片悬停动效保留 |
| 统计页 | 8 张统计卡（`StatisticsView.xaml:17-166`） | 8 色渐变 + 投影 | `StatCard`；完成率卡用 `SetProgress`（与现有进度槽写法一致） |
| 统计页 | 评分分布、年度趋势、导演/演员排行、图例 | 写死紫/浅紫轨道 | 主/次色 + `Skin.TrackBrush`；图例方块用主/次色 |
| 热力图 | 4 张统计卡、格子、图例 | code-behind 四套渐变；格子颜色按 `isDark` 手写 | 卡片换 `StatCard`；格子数据色保留；图例文字走 `MaterialDesignHintForeground` |
| 关系图 | 工具栏图标、图例；节点/连线 code-behind | 图标/图例写死品牌紫；节点深色 | 图标/图例走主/次色；节点深色处理列入 P1（见第 8 节） |
| 电影库 | 播放按钮、评分星、列表卡片 | code-behind 写死 `#7986CB/#FFD700` 与深色兜底 | 第一版仅替换品牌紫家族与明显冲突项；其余列入 P1 |
| 播放器覆盖层 | “继续播放”按钮 | 写死 `#7C4DFF` | 改为 `MaterialDesign.Brush.Primary`；其余深色不动 |
| 对话框 | `AppMessageBox` / 各设置弹窗 | 继承 MDIX | 不改结构，仅纳入浅色巡检 |
| 全局 | 滚动条 | `SkinBase.xaml` 自定义宽度样式 | 保留宽度样式；删除无人引用的颜色刷子 |

---

## 7. 改动边界

### 7.1 允许改动

- `EasyMovie.Client/Themes/`：皮肤目录、`LoadSkin`、`SkinBase` 清理。
- `EasyMovie.Client/Controls/StatCard.*`：沿用分支版本并修数值色/绑定/轨道色。
- `EasyMovie.Client/Views/`：设置、首页、统计、热力图、关系、播放器覆盖层、电影库的**颜色替换**。
- `EasyMovie.Client/Strings/Strings.zh-CN.xaml` 与 `Strings.en-US.xaml`：**必须成对修改，键集一致**。
- `EasyMovie.Core/AppSettings.cs`：仅限 `SkinName` 默认值与一次性迁移（可选）。
- `acceptance/theme-audit.js`：新增/扩展（静态检查，不改产品行为）。
- `MovieListHeadlessTest/SkinShotCapture.cs`：截图验收工具。
- `EasyMovie.Client.Tests`：主题资源/目录的单元测试（Windows）。

### 7.2 明确不做

- 不改数据库、EF 模型、业务服务、元数据抓取、AI 对话。
- 不引入新 NuGet 包、不引入第三方 UI 库或图标集。
- 不新增自定义控件模板、不改字体/布局/间距/动效体系。
- 不做海报取色、任意 HEX、主题导入导出、主题市场等新功能。
- 不美化播放器覆盖层、不重做导航结构、不调整窗口尺寸。
- 不把图表数据色/标签色板改成主题色（它们要跨皮肤稳定表达数据）。

### 7.3 兼容与迁移

- `SkinName` 历史值：`Dark` → 默认紫（主题由 `System` 改为 `Dark`，保留用户当时的暗色预期）；`Light` → 默认紫（主题由 `System` 改为 `Light`）；空值/未知值 → 默认紫，主题不变。一次性写回。
- 主题设置仍保存为 `AppThemeMode` + `SkinName` 两个字段，不新增配置文件格式，避免 P2 的 `ThemeProfile` 提前进入。
- 皮肤加载失败（资源缺失）时回退默认紫，并记录日志；不允许出现无标题栏文字的极端情况。

### 7.4 验收与验证

**Linux 沙箱可做**
- `node acceptance/theme-audit.js` 退出码 0（当前 22 处命中需清零）。
- 中英词典键集对比、`acceptance/i18n-audit.js`。
- 静态检查：新增 XAML 不得再出现品牌紫色字面量、不得新增 `LinearGradientBrush` 统计卡。

**Windows 必做**
- `dotnet build EasyMovie.sln -c Debug`、`dotnet test`、`MovieListHeadlessTest`。
- 主题机制探针：浅色/深色各记录一次 `MaterialDesignPaper/Body/Divider`，确认确实变化；若不变，再切 PaletteHelper 路线。
- `SkinShotCapture` 输出 2 主题 × 4 皮肤共 8 张设置页截图；另对首页/统计/热力图/关系页各截明暗两张，人工核对。
- 浅色主题下逐页检查：卡片文字、柱条轨道、图例、关系图节点、对话框、状态栏。

---

## 8. 优先级与批次

| 优先级 | 批次 | 内容 | 产出 |
|---|---|---|---|
| P0 | 批次 1 | 皮肤模型（4 套、去伪皮肤、默认与迁移）、`SkinBase` 清理 | 皮肤目录 + 加载逻辑 |
| P0 | 批次 2 | 设置页外观区：明暗三态 + 皮肤卡列表 + 选中描边 | 可用的换肤入口 |
| P0 | 批次 3 | 语义色落地：22 处品牌紫清零、标题栏明暗对、`Skin.ValueBrush`/`Skin.TrackBrush` | 换肤真正覆盖外壳 |
| P0 | 批次 4 | 17 张统计卡统一为 `StatCard`，图表主/次色与中性轨道 | 视觉统一 |
| P0 | 批次 5 | 验收防线：`theme-audit.js`、8 张皮肤截图、明暗机制探针 | 可回归 |
| P1 | 批次 6 | 残余硬编码巡检：电影库 code-behind、详情金色、关系图节点/图例、状态栏 | 浅色一致性 |
| P1 | 批次 7 | 代码生成控件的换肤刷新验证（热力图/柱条/关系图重建时机） | 无“旧色残留” |
| P2 | 后续版本 | 海报取色 + 模糊铺底；自定义 HEX；主题 JSON 分享 | 单独立项 |

**分支操作建议**：从 `main` 新建 `feature/skin-upgrade`，按文件挑选分支内容（不整分支合并）：保留 `SkinCatalog/SkinPalette/StatCard/theme-audit/SkinShotCapture` 与各页颜色替换；剔除 `PosterAccentExtractor`、`ThemeProfile`、`CustomPrimaryHex`、`MainWindow` 的详情背景层与 `--ui-shot/--detail-shot` 钩子。

---

## 9. 建议的第一版落地范围

**In（第一版只做这些）**

1. 主题 3 态（随系统/深色/浅色）在设置页可选并即时生效。
2. 皮肤 4 套（默认紫/蓝海/森林/日落），每套包含主色、次色、标题栏明暗两组色值。
3. 设置页皮肤卡列表由目录驱动，选中态用描边而不是透明度。
4. 界面外壳品牌紫清零：统计页、首页、关系页、播放器按钮、设置页色块。
5. 17 张统计卡统一为中性 `StatCard`，数值色与轨道色按明暗适配。
6. 统计页图表主/次色 + 中性轨道；图例同步。
7. `theme-audit.js` 纳入验收；Windows 输出 2 主题 × 4 皮肤截图。
8. 中英词典同步，删除废弃的暗夜/亮白键（或改为默认紫）。

**Out（第一版不做，避免范围蔓延）**

- 海报取色、模糊海报背景、详情页上下文色。
- 自定义任意 HEX 主色。
- 主题 JSON 导入/导出与分享。
- 播放器深色覆盖层改浅色。
- 关系图节点重绘、电影库卡片重排、字体/间距/动效调整。
- 新增皮肤数量、主题市场、跟随时间自动切换等额外能力。

**第一版完成标志**：同一份影片库，在浅色/深色两套主题下、任意一套皮肤下，界面只呈现“中性底 + 一个强调色 + 一条识别标题栏”，没有彩色渐变卡片、没有品牌紫残留、没有浅色下读不清的文字；`theme-audit.js` 退出码 0，8 张截图可归档对比。

---

## 附录：当前 `theme-audit.js` 命中分布（main）

| 文件 | 命中 | 说明 |
|---|---|---|
| `Views/StatisticsView.xaml` | 13 | 8 张渐变卡、填充条、轨道、图例、排行标记 |
| `Views/DashboardView.xaml` | 2 | 首张统计卡渐变两停点 |
| `Views/MovieRelationView.xaml` | 3 | 工具栏图标、导演/多跳图例 |
| `Views/SettingsView.xaml` | 2 | 暗夜/亮白色块 |
| `Views/PlayerOverlayWindow.xaml` | 1 | 继续播放按钮 |
| `Views/WatchHeatmapView.xaml.cs` | 1 | 四张渐变卡的第一张色值 |
| **合计** | **22** | 分支实现后为 0 |

> 该脚本只覆盖“品牌紫家族”。第一版完成后，P1 批次应把审计口径扩展到“统计卡不得使用 `LinearGradientBrush`/`DropShadowEffect`”，并对 `MovieRelationView` 的深色遮罩、`MainWindow` 的金色等做逐项确认或加入白名单。
