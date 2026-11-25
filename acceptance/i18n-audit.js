// i18n 残留审计：找出"英文界面里仍会显示中文"的地方。
//
// 用法： node acceptance/i18n-audit.js [--md <输出文件>]
//
// 判定口径（重要，避免把注释/日志当问题）：
//  - XAML：先剥掉 <!-- --> 注释与 xml:space 无关内容，只保留"属性值"和"元素文本"，其中含汉字即视为 UI 硬编码。
//  - C#  ：剥掉行注释/块注释，只取双引号字符串字面量；命中后再按调用上下文分成
//          UI（Text=/Content=/ToolTip=/Title=/MessageBox/...）与 非UI（Log/异常/文件路径/SQL），
//          只有 UI 类才算"会显示给用户"。
//
// 输出：控制台摘要 + 明细；--md 时同时写 Markdown 报告。

const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..', 'EasyMovie.Client');
const HAN = /\p{Script=Han}/u;

// 明确的"非 UI"上下文：日志、异常消息、SQL、路径、正则、调试输出
const NON_UI_HINTS = [
  /Log\.(Information|Warning|Error|Debug|Fatal|Verbose)/,
  /LogStartup\(/,
  /Debug\.WriteLine/,
  /Console\.Write/,
  /throw new/,
  /Serilog/,
  /\.Message\b/,
  /Path\.Combine|Directory\.|File\./,
  /ArgumentException|InvalidOperationException|FormatException/,
  /SELECT |INSERT |UPDATE |DELETE |WHERE /i,
];

const UI_HINTS = [
  /\.Text\s*=/, /\.Content\s*=/, /\.ToolTip\s*=/, /\.Title\s*=/,
  /MessageBox/, /AppMessageBox/, /Header\s*=/, /PlaceholderText/,
  /Label\s*=/, /\.Tag\s*=/, /StatusBarText/, /Watermark/, /Hint/,
];

// 日志类调用：中文字面量只要落在它的括号内，就一定不是 UI 文案。
// 必须按位置判断——同一行里往往还含 Title=/Text= 等 UI 关键字（如 try{...}catch{Log.Error(ex,"…")}），
// 只看"本行出现过 UI 关键字"会把日志误报成 UI。
const LOG_CALL = /(Log\.(Information|Warning|Error|Debug|Fatal|Verbose)|LogStartup|Debug\.WriteLine|Console\.Write(Line)?)\s*\(/;

function insideCall(lineText, litCol, re) {
  const r = new RegExp(re.source, 'g');
  let mm;
  while ((mm = r.exec(lineText))) {
    if (mm.index >= litCol) continue;
    const seg = lineText.slice(mm.index, litCol);
    let depth = 0, inStr = false;
    for (let i = 0; i < seg.length; i++) {
      const ch = seg[i];
      if (ch === '\\') { i++; continue; }
      if (ch === '"') inStr = !inStr;
      else if (!inStr && ch === '(') depth++;
      else if (!inStr && ch === ')') depth--;
    }
    if (depth > 0) return true;
  }
  return false;
}

function walk(dir, ext, out = []) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) {
      if (['obj', 'bin', 'Strings'].includes(e.name)) continue;
      walk(p, ext, out);
    } else if (e.name.endsWith(ext)) out.push(p);
  }
  return out;
}

function stripXmlComments(s) {
  // 保留换行，便于行号对齐
  return s.replace(/<!--[\s\S]*?-->/g, m => m.replace(/[^\n]/g, ' '));
}

function stripCsComments(s) {
  // 块注释 -> 空白（保留换行）；行注释 -> 空白
  let r = s.replace(/\/\*[\s\S]*?\*\//g, m => m.replace(/[^\n]/g, ' '));
  r = r.replace(/(^|[^:"'])\/\/[^\n]*/g, (m, p1) => p1 + ' '.repeat(m.length - p1.length));
  return r;
}

function lineOf(text, index) {
  let n = 1;
  for (let i = 0; i < index; i++) if (text[i] === '\n') n++;
  return n;
}

function auditXaml(file) {
  const raw = fs.readFileSync(file, 'utf8');
  const text = stripXmlComments(raw);
  const hits = [];

  // 1) 属性值：  Attr="...中文..."
  const attrRe = /([A-Za-z_][\w.:]*)\s*=\s*"([^"]*)"/g;
  let m;
  while ((m = attrRe.exec(text))) {
    const [, attr, val] = m;
    if (!HAN.test(val)) continue;
    // 纯 {StaticResource X} 之类不含汉字，不会命中；命中说明是硬编码
    hits.push({ kind: 'attr', name: attr, value: val, line: lineOf(text, m.index) });
  }

  // 2) 元素文本： >中文<
  const textRe = />([^<>{}]*\p{Script=Han}[^<>{}]*)</gu;
  while ((m = textRe.exec(text))) {
    const val = m[1].trim();
    if (!val) continue;
    hits.push({ kind: 'text', name: '(元素文本)', value: val, line: lineOf(text, m.index) });
  }

  return hits;
}

function auditCs(file) {
  const raw = fs.readFileSync(file, 'utf8');
  const text = stripCsComments(raw);
  const hits = [];
  const strRe = /"((?:[^"\\\n]|\\.)*)"/g;
  let m;
  while ((m = strRe.exec(text))) {
    const val = m[1];
    if (!HAN.test(val)) continue;
    // 行内定位：literal 的列号用于判断它是否落在某个日志调用的括号里
    const lineStart = text.lastIndexOf('\n', m.index) + 1;
    const lineEndIdx = text.indexOf('\n', m.index);
    const lineText = text.slice(lineStart, lineEndIdx === -1 ? text.length : lineEndIdx);
    const litCol = m.index - lineStart;
    const line = lineOf(text, m.index);
    const inLogCall = insideCall(lineText, litCol, LOG_CALL);
    const nonUi = inLogCall || NON_UI_HINTS.some(r => r.test(lineText) || r.test(val));
    const ui = UI_HINTS.some(r => r.test(lineText));
    const kind = inLogCall ? 'non-ui' : (nonUi && !ui ? 'non-ui' : ui ? 'ui' : 'unknown');
    hits.push({ kind, name: '', value: val, line, ctx: lineText.trim() });
  }
  return hits;
}

function fmt(h) {
  return `  ${String(h.line).padStart(4)}  [${h.kind}${h.name ? ' ' + h.name : ''}] ${JSON.stringify(h.value).slice(0, 90)}`;
}

// 中文字典的 值->键 反查表：用于判断某个硬编码字面量是否已有现成键可复用（避免重复造键）
const ZH_DICT = (() => {
  const txt = fs.readFileSync(path.join(ROOT, 'Strings', 'Strings.zh-CN.xaml'), 'utf8');
  const map = new Map();
  for (const m of txt.matchAll(/x:Key="([^"]+)"[^>]*>([^<]*)</g)) {
    const v = m[2].trim();
    if (v && !map.has(v)) map.set(v, m[1]);
  }
  return map;
})();

function reuseOf(value) {
  const v = value.trim();
  if (ZH_DICT.has(v)) return ZH_DICT.get(v);
  return null;
}

const report = [];
let totalUi = 0, totalNonUi = 0, totalUnknown = 0;

for (const file of walk(ROOT, '.xaml')) {
  const hits = auditXaml(file);
  if (!hits.length) continue;
  const rel = path.relative(path.resolve(__dirname, '..'), file);
  totalUi += hits.length;
  report.push({ rel, hits });
}

const csReport = [];
for (const file of walk(ROOT, '.cs')) {
  const hits = auditCs(file);
  if (!hits.length) continue;
  const rel = path.relative(path.resolve(__dirname, '..'), file);
  const ui = hits.filter(h => h.kind === 'ui');
  const unknown = hits.filter(h => h.kind === 'unknown');
  const nonUi = hits.filter(h => h.kind === 'non-ui');
  totalUi += ui.length;
  totalUnknown += unknown.length;
  totalNonUi += nonUi.length;
  if (ui.length || unknown.length) csReport.push({ rel, ui, unknown, nonUiCount: nonUi.length });
}

// ── 输出 ──
console.log('================ XAML 硬编码中文（会直接渲染）================');
for (const r of report.sort((a, b) => b.hits.length - a.hits.length)) {
  console.log(`\n${r.rel}  (${r.hits.length})`);
  for (const h of r.hits) { const k = reuseOf(h.value); console.log(fmt(h) + (k ? "   复用:" + k : "   需新增")); }
}

console.log('\n================ C# 里的中文字面量 ================');
for (const r of csReport.sort((a, b) => (b.ui.length + b.unknown.length) - (a.ui.length + a.unknown.length))) {
  console.log(`\n${r.rel}  UI=${r.ui.length} 待判=${r.unknown.length} 非UI(日志/异常等,已排除)=${r.nonUiCount}`);
  for (const h of r.ui) console.log(fmt(h) + `   << ${h.ctx.slice(0, 70)}`);
  for (const h of r.unknown) console.log(fmt(h) + `   ?? ${h.ctx.slice(0, 70)}`);
}

console.log('\n================ 汇总 ================');
console.log(`XAML 命中（属性/文本）: ${report.reduce((s, r) => s + r.hits.length, 0)} 处，涉及 ${report.length} 个文件`);
console.log(`C# UI 命中: ${csReport.reduce((s, r) => s + r.ui.length, 0)} 处；待人工判定: ${totalUnknown} 处；已排除的非 UI: ${totalNonUi} 处`);

// ── 附加校验：键完整性（比"残留中文"更容易埋雷的地方）──
// XAML 里的 {DynamicResource X} 一旦 X 不存在，界面会**静默空白**（不报错），
// 因此必须静态核对：所有被引用的语言键在两套词典里都存在，且两套词典键集一致、无空值。
{
  const zhTxt = fs.readFileSync(path.join(ROOT, 'Strings', 'Strings.zh-CN.xaml'), 'utf8');
  const enTxt = fs.readFileSync(path.join(ROOT, 'Strings', 'Strings.en-US.xaml'), 'utf8');
  const zh = new Map([...zhTxt.matchAll(/x:Key="([^"]+)"[^>]*>([\s\S]*?)<\/sys:String>/g)].map(m => [m[1], m[2]]));
  const en = new Map([...enTxt.matchAll(/x:Key="([^"]+)"[^>]*>([\s\S]*?)<\/sys:String>/g)].map(m => [m[1], m[2]]));

  const refs = new Map(); // key -> 首个引用位置
  for (const f of walk(ROOT, '.xaml')) {
    for (const m of fs.readFileSync(f, 'utf8').matchAll(/\{(?:Static|Dynamic)Resource\s+([A-Za-z_]\w*)\}/g)) {
      const k = m[1];
      if (!zh.has(k) && !en.has(k)) continue;   // 主题刷子/转换器，不是语言键
      if (!refs.has(k)) refs.set(k, path.basename(f));
    }
  }
  const missZh = [...refs].filter(([k]) => !zh.has(k));
  const missEn = [...refs].filter(([k]) => !en.has(k));

  // C# 侧引用：GetString/Str 返回的是键名本身，缺键不会报错，只会把键名漏到界面上
  const csRefs = new Map();
  for (const f of walk(ROOT, '.cs')) {
    const txt = stripCsComments(fs.readFileSync(f, 'utf8'));
    for (const m of txt.matchAll(/(?:LanguageManager\.GetString|\bStr)\(\s*"([A-Za-z_]\w*)"\s*[,)]/g)) {
      if (!csRefs.has(m[1])) csRefs.set(m[1], path.basename(f));
    }
  }
  const csMissZh = [...csRefs].filter(([k]) => !zh.has(k));
  const csMissEn = [...csRefs].filter(([k]) => !en.has(k));
  const onlyZh = [...zh.keys()].filter(k => !en.has(k));
  const onlyEn = [...en.keys()].filter(k => !zh.has(k));
  const blank = [...zh].filter(([, v]) => !v.trim()).map(([k]) => 'zh:' + k)
    .concat([...en].filter(([, v]) => !v.trim()).map(([k]) => 'en:' + k));

  console.log('\n================ 语言键完整性 ================');
  console.log(`XAML 引用的语言键: ${refs.size} 个`);
  console.log('zh 词典缺键: ' + (missZh.length ? missZh.map(([k, f]) => `${k}@${f}`).join(', ') : '无'));
  console.log('en 词典缺键: ' + (missEn.length ? missEn.map(([k, f]) => `${k}@${f}`).join(', ') : '无'));
  console.log('仅 zh 有: ' + (onlyZh.length ? onlyZh.join(', ') : '无'));
  console.log('仅 en 有: ' + (onlyEn.length ? onlyEn.join(', ') : '无'));
  console.log('空/纯空白值: ' + (blank.length ? blank.join(', ') : '无'));
  console.log(`C# 引用的语言键: ${csRefs.size} 个`);
  console.log('C# 缺键(zh): ' + (csMissZh.length ? csMissZh.map(([k, f]) => `${k}@${f}`).join(', ') : '无'));
  console.log('C# 缺键(en): ' + (csMissEn.length ? csMissEn.map(([k, f]) => `${k}@${f}`).join(', ') : '无'));
  const bad = missZh.length + missEn.length + onlyZh.length + onlyEn.length + blank.length
    + csMissZh.length + csMissEn.length;
  if (bad > 0) {
    console.log('结论：有键完整性问题（界面可能静默空白或直接显示键名）');
    process.exitCode = 1;
  } else {
    console.log('结论：键完整，无空白值');
  }
}
