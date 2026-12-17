// 皮肤/主题审计：防止换肤成果被硬编码颜色改回去。
//
// 用法： node acceptance/theme-audit.js
//
// 判定口径（重要，避免把数据色当问题）：
//  1) 品牌紫残留：只扫 EasyMovie.Client 下的 .xaml / .cs，
//     命中集合是"品牌紫家族"字面量：#7C4DFF / #B388FF / #9C27B0 / #673AB7 / #AA00FF / #E8E0F7 / #F3E5F5。
//     白名单里的是**数据色**，必须保留硬编码：
//       * 标签/分类的可选色板（用户存进数据库的值，跟主题无关）
//       * 图表数据系列色（每根柱子自己的颜色，属于数据可视化）
//       * SkinCatalog 的皮肤定义（皮肤本来就是"一组颜色"，是数据源本身）
//     其余命中即视为"外壳写死品牌紫"。
//  2) 行容器令牌：DataGridRow / ListBoxItem 样式的 Background setter 必须是
//     {DynamicResource Skin.Row*}；三态（常态/悬停/选中）不能再写死 #01FFFFFF / #0A000000 / #1A000000。
//  3) 滚动条：必须 BasedOn MaterialDesignScrollBarMinimal（透明轨道、无箭头），
//     尺寸与颜色必须来自 Skin.ScrollBar* 令牌，样式内不得出现硬编码色。
//  4) MaterialDesign*Background：列表与皮肤外壳文件里只允许白名单键，
//     避免"令牌一套、MDIX 默认底色又盖回去"。
//  5) 列表区硬编码色：MovieListView 内不得再有灰/黑遮罩；
//     海报渐变、海报白字、金色星星/收藏徽标属于数据色，登记在白名单里。
//
// 退出码：有问题 1，干净 0。

const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..', 'EasyMovie.Client');

// ── 1. 品牌紫家族 ────────────────────────────────────────────────
const BRAND = /#(7C4DFF|B388FF|9C27B0|673AB7|AA00FF|E8E0F7|F3E5F5)\b/gi;

// 数据色白名单：文件 + 说明
const ALLOW_FILES = new Map([
  ['Themes/SkinCatalog.cs', '皮肤定义本身就是一组颜色（数据源）'],
  ['Converters/Converters.cs', '标签可选色板（入库值）'],
  ['DbHelper.cs', '种子标签色板（入库值）'],
  ['Views/CategoryTagManageView.xaml.cs', '分类/标签可选色板（入库值）'],
]);

// 同一文件里只放过"图表数据系列"行
const ALLOW_LINE = [
  // 统计页的分类/图表系列色：柱子自己的颜色，跟主题无关
  { file: 'Views/StatisticsView.xaml.cs', re: /CategoryColors|"#(7C4DFF|9C27B0)"\s*(,|$|\s*})/, why: '图表数据系列色' },
  { file: 'Views/StatisticsView.xaml.cs', re: /Color\s*=\s*"#9C27B0"/, why: '类型分布柱条系列色' },
  { file: 'Views/StatisticsView.xaml.cs', re: /_color\s*=\s*"#7C4DFF"/, why: '柱条默认系列色' },
];

// ── 4. MaterialDesign*Background 允许范围 ───────────────────────
// 只约束列表/皮肤外壳文件；其他页面的历史用法不在本次皮肤整改范围内。
const MD_BG_SCOPE = new Set([
  'Views/MovieListView.xaml',
  'Views/OnlineSearchView.xaml',
  'Views/SettingsView.xaml',
  'Views/AddMovieToCollectionDialog.xaml',
  'Themes/SkinBase.xaml',
]);

// 确属图像占位/数据区，允许保留的 MDIX 底色键（键名 → 理由）。
// 目前列表区已全部改用 Skin.*，故为空；后续需要例外时在此登记，不要默默放行。
const MD_BG_ALLOW = new Map([]);

// ── 5. 列表区硬编码色白名单（数据色/海报遮罩） ───────────────────
const LITERAL_SCOPE = new Set(['Views/MovieListView.xaml']);
const LITERAL_PATTERN = /#[0-9A-Fa-f]{3,8}\b|(?:Foreground|Background|Fill|BorderBrush|Color)="(?:White|Black|Gray|Goldenrod)"/;
const LITERAL_ALLOW = [
  { re: /GradientStop[^>]*Color="#(?:00000000|99000000|DD000000)"/, why: '海报底部渐变遮罩（叠在封面图上的可读性色）' },
  { re: /Foreground="#BBFFFFFF"/, why: '海报渐变上的年份文字' },
  { re: /Foreground="#FFD700"/, why: '海报评分星（数据色）' },
  { re: /(?:Foreground|Background)="Goldenrod"/, why: '评分星/收藏徽标（数据色）' },
  { re: /(?:Foreground|Background)="White"/, why: '海报占位图与数据徽标上的白字' },
];

function walk(dir, out = []) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name === 'bin' || entry.name === 'obj') continue;
      walk(full, out);
    } else if (/\.(xaml|cs)$/i.test(entry.name)) {
      out.push(full);
    }
  }
  return out;
}

const files = walk(ROOT).map(full => ({
  full,
  rel: path.relative(ROOT, full).split(path.sep).join('/'),
  lines: fs.readFileSync(full, 'utf8').split(/\r?\n/),
}));

function styleBlocks(lines) {
  const blocks = [];
  let depth = 0;
  let start = 0;
  let buf = [];
  lines.forEach((line, i) => {
    if (/<Style[\s>]/.test(line)) {
      if (depth === 0) {
        start = i;
        buf = [];
      }
      depth++;
    }
    if (depth > 0) buf.push(line);
    if (/<\/Style>/.test(line)) {
      depth = Math.max(0, depth - 1);
      if (depth === 0) {
        const text = buf.join('\n');
        const m = text.match(/TargetType="(?:\{x:Type\s+)?([\w:.]+)\}?"/);
        blocks.push({ line: start + 1, rel: '', target: m ? m[1] : '', text });
        buf = [];
      }
    }
  });
  return blocks;
}

const problems = {
  brand: [],
  row: [],
  scroll: [],
  mdBackground: [],
  literal: [],
};
const allowedBrand = [];
const allowedLiteral = [];

for (const file of files) {
  // ── 1. 品牌紫 ──
  file.lines.forEach((line, i) => {
    if (!BRAND.test(line)) return;
    BRAND.lastIndex = 0;
    const color = line.match(BRAND)[0];
    if (ALLOW_FILES.has(file.rel)) {
      allowedBrand.push(`${file.rel}:${i + 1} ${color} (${ALLOW_FILES.get(file.rel)})`);
      return;
    }
    const lineRule = ALLOW_LINE.find(r => r.file === file.rel && r.re.test(line));
    if (lineRule) {
      allowedBrand.push(`${file.rel}:${i + 1} ${color} (${lineRule.why})`);
      return;
    }
    problems.brand.push({ rel: file.rel, line: i + 1, color, text: line.trim() });
  });

  // ── 4. MaterialDesign*Background ──
  if (MD_BG_SCOPE.has(file.rel)) {
    file.lines.forEach((line, i) => {
      for (const m of line.matchAll(/\{DynamicResource\s+(MaterialDesign\w*Background)\}/g)) {
        if (MD_BG_ALLOW.has(m[1])) continue;
        problems.mdBackground.push({ rel: file.rel, line: i + 1, key: m[1], text: line.trim() });
      }
    });
  }

  // ── 5. 列表区硬编码色 ──
  if (LITERAL_SCOPE.has(file.rel)) {
    file.lines.forEach((line, i) => {
      if (!LITERAL_PATTERN.test(line)) return;
      const allow = LITERAL_ALLOW.find(r => r.re.test(line));
      if (allow) {
        allowedLiteral.push(`${file.rel}:${i + 1} (${allow.why})`);
        return;
      }
      problems.literal.push({ rel: file.rel, line: i + 1, text: line.trim() });
    });
  }

  // ── 2/3. 样式块结构规则（只扫 xaml） ──
  if (!file.rel.endsWith('.xaml')) continue;
  for (const block of styleBlocks(file.lines)) {
    if (block.target === 'DataGridRow' || block.target === 'ListBoxItem') {
      const bgSetters = [...block.text.matchAll(/<Setter[^>]*Property="Background"[^>]*Value="([^"]*)"/g)]
        .map(m => m[1]);
      for (const value of bgSetters) {
        if (!/^\{DynamicResource\s+Skin\./.test(value)) {
          problems.row.push({ rel: file.rel, line: block.line, text: `${block.target} Background=${value} 未走皮肤行令牌` });
        }
      }
      if (!/Skin\.Row/.test(block.text)) {
        problems.row.push({ rel: file.rel, line: block.line, text: `${block.target} 样式未使用 Skin.Row* 令牌` });
      }
    }

    if (block.target === 'ScrollBar') {
      if (!/BasedOn="\{StaticResource MaterialDesignScrollBarMinimal\}"/.test(block.text)) {
        problems.scroll.push({ rel: file.rel, line: block.line, text: 'ScrollBar 未继承 MaterialDesignScrollBarMinimal' });
      }
      if (!/Skin\.ScrollBar/.test(block.text)) {
        problems.scroll.push({ rel: file.rel, line: block.line, text: 'ScrollBar 样式未使用 Skin.ScrollBar* 令牌' });
      }
      const color = block.text.match(/#[0-9A-Fa-f]{3,8}\b/);
      if (color) {
        problems.scroll.push({ rel: file.rel, line: block.line, text: `ScrollBar 样式仍有硬编码色 ${color[0]}` });
      }
    }
  }
}

function printSection(title, items, emptyText) {
  console.log(`[${title}] ${items.length ? `发现 ${items.length} 处` : emptyText}`);
  for (const it of items) {
    console.log(`  ${it.rel}:${it.line}  ${it.text}`);
  }
}

console.log('=== 皮肤主题审计 ===');
console.log(`  品牌紫白名单（数据色，保留）：${allowedBrand.length} 处`);
console.log(`  列表区数据色白名单（保留）：${allowedLiteral.length} 处`);
console.log('');
printSection('1 品牌紫残留', problems.brand, '无');
printSection('2 行容器令牌', problems.row, '全部走 Skin.Row* 令牌');
printSection('3 滚动条 Minimal/令牌', problems.scroll, '全部继承 Minimal 并使用 Skin.ScrollBar* 令牌');
printSection('4 MaterialDesign*Background', problems.mdBackground, '列表/外壳无 MDIX 底色残留');
printSection('5 列表区硬编码色', problems.literal, '仅剩白名单里的数据色/海报遮罩');

const total = Object.values(problems).reduce((n, list) => n + list.length, 0);
console.log('');
console.log(total === 0 ? '结论：皮肤令牌链路完整，无硬编码回退。' : '结论：仍有硬编码/非令牌用法，见上。');
process.exit(total === 0 ? 0 : 1);
