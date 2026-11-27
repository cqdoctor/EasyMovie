// 品牌色残留审计：找出"界面外壳仍写死品牌紫"的地方，防止换肤改回硬编码。
//
// 用法： node acceptance/theme-audit.js
//
// 判定口径（重要，避免把数据色当问题）：
//  - 只扫 EasyMovie.Client 下的 .xaml / .cs。
//  - 命中集合是"品牌紫家族"字面量：#7C4DFF / #B388FF / #9C27B0 / #673AB7 / #AA00FF / #E8E0F7 / #F3E5F5。
//  - 白名单里的是**数据色**，必须保留硬编码：
//      * 标签/分类的可选色板（用户存进数据库的值，跟主题无关）
//      * 图表数据系列色（每根柱子自己的颜色，属于数据可视化）
//      * SkinCatalog 的皮肤定义（皮肤本来就是"一组颜色"，是数据源本身）
//      * SkinPalette 的兜底色（资源缺失时的最后防线）
//  - 其余命中即视为"外壳写死品牌紫"，应当改用
//    {DynamicResource MaterialDesign.Brush.Primary|Secondary} 或 {DynamicResource Skin.PrimaryColor}。
//
// 退出码：有问题 1，干净 0。

const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..', 'EasyMovie.Client');

// 品牌紫家族：换肤后不该再以字面量形式出现在外壳里
const BRAND = /#(7C4DFF|B388FF|9C27B0|673AB7|AA00FF|E8E0F7|F3E5F5)\b/gi;

// 数据色白名单：文件 + 说明
const ALLOW_FILES = new Map([
  ['Themes/SkinCatalog.cs', '皮肤定义本身就是一组颜色（数据源）'],
  ['Themes/SkinPalette.cs', '资源缺失时的兜底色'],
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

const hits = [];
const allowed = [];
for (const file of walk(ROOT)) {
  const rel = path.relative(ROOT, file).split(path.sep).join('/');
  const lines = fs.readFileSync(file, 'utf8').split(/\r?\n/);
  lines.forEach((line, i) => {
    if (!BRAND.test(line)) return;
    BRAND.lastIndex = 0;
    const color = line.match(BRAND)[0];
    if (ALLOW_FILES.has(rel)) {
      allowed.push(`${rel}:${i + 1} ${color} (${ALLOW_FILES.get(rel)})`);
      return;
    }
    const lineRule = ALLOW_LINE.find(r => r.file === rel && r.re.test(line));
    if (lineRule) {
      allowed.push(`${rel}:${i + 1} ${color} (${lineRule.why})`);
      return;
    }
    hits.push({ rel, line: i + 1, color, text: line.trim() });
  });
}

console.log('=== 品牌色残留审计 ===');
console.log(`白名单（数据色，保留）：${allowed.length} 处`);
console.log(`外壳硬编码（应修）：${hits.length} 处`);
if (hits.length) {
  console.log('');
  for (const h of hits) console.log(`  ${h.rel}:${h.line}  ${h.color}  ${h.text}`);
  console.log('');
  console.log('改用 {DynamicResource MaterialDesign.Brush.Primary|Secondary} 或 {DynamicResource Skin.PrimaryColor}');
}
console.log('');
console.log(hits.length === 0 ? '结论：外壳无品牌色硬编码。' : '结论：仍有外壳硬编码，见上。');
process.exit(hits.length === 0 ? 0 : 1);
