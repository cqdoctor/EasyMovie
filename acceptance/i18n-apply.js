// i18n 批量替换工具（XAML + C#），并补齐两套语言词典。
//
// 用法： node acceptance/i18n-apply.js acceptance/maps/<映射文件>.json
//
// 映射文件两种模式：
//  A) XAML（entries）：中文字面量 → {DynamicResource Key}
//     { "file": "...xaml", "anchor": "Settings_", "entries": [ { "key","zh","en" } ] }
//  B) C#（pairs）：显式从/到字符串替换（插值串、拼接前缀都能精确控制）
//     { "file": "...cs", "pairs": [ { "from": "原串", "to": "替换串" } ],
//       "keys": [ { "key","zh","en" } ] }
//
// 规则：
//  - 只替换"完全一致"的片段；注释里的出现跳过（C# 行注释/块注释、XAML 注释）；
//  - 幂等：词典已有键不重复写；某条目 0 命中单独告警；每个 pair 报告命中次数，便于复核；
//  - 词典条目追加到 </ResourceDictionary> 之前，zh-CN / en-US 顺序一致。

const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..');
const mapFile = process.argv[2];
if (!mapFile) {
  console.error('用法: node acceptance/i18n-apply.js <映射json>');
  process.exit(2);
}

const spec = JSON.parse(fs.readFileSync(mapFile, 'utf8'));
const target = path.join(ROOT, spec.file);

function commentRanges(text, mode) {
  const r = [];
  if (mode === 'cs') {
    for (const m of text.matchAll(/\/\*[\s\S]*?\*\//g)) r.push([m.index, m.index + m[0].length]);
    for (const m of text.matchAll(/\/\/[^\n]*/g)) r.push([m.index, m.index + m[0].length]);
  } else {
    for (const m of text.matchAll(/<!--[\s\S]*?-->/g)) r.push([m.index, m.index + m[0].length]);
  }
  return r;
}

/** 把 text 里所有 needle 换成 repl（跳过注释区间），返回 [新文本, 命中数] */
function replaceAll(text, needle, repl, ranges) {
  const inComment = i => ranges.some(([a, b]) => i >= a && i < b);
  let hits = 0, cursor = 0, out = '';
  while (true) {
    const at = text.indexOf(needle, cursor);
    if (at < 0) break;
    out += text.slice(cursor, at);
    if (inComment(at)) out += needle;
    else { out += repl; hits++; }
    cursor = at + needle.length;
  }
  out += text.slice(cursor);
  return [out, hits];
}

const results = [];
const dictRows = [];

if (spec.entries) {
  // ── 模式 A：XAML 字面量 → DynamicResource ──
  for (const e of spec.entries) {
    if (!e.key || !e.zh || !e.en) throw new Error('条目缺字段: ' + JSON.stringify(e));
    if (spec.anchor && !e.key.startsWith(spec.anchor)) throw new Error(`键名不符合前缀 ${spec.anchor}: ${e.key}`);
    const text = fs.readFileSync(target, 'utf8');
    const [out, hits] = replaceAll(text, `"${e.zh}"`, `"{DynamicResource ${e.key}}"`, commentRanges(text, 'xaml'));
    if (hits > 0) fs.writeFileSync(target, out);
    results.push({ id: e.key, hits });
    dictRows.push(e);
  }
}

if (spec.pairs) {
  // ── 模式 B：C#（或任意文本）显式片段替换 ──
  for (const p of spec.pairs) {
    if (!p.from || p.to === undefined) throw new Error('pair 缺字段: ' + JSON.stringify(p));
    const text = fs.readFileSync(target, 'utf8');
    const [out, hits] = replaceAll(text, p.from, p.to, commentRanges(text, 'cs'));
    if (hits > 0) fs.writeFileSync(target, out);
    results.push({ id: p.from.slice(0, 46), hits });
  }
  if (spec.keys) dictRows.push(...spec.keys);
}

// ── 词典补齐 ──
const summary = [];
for (const d of [{ lang: 'zh-CN', field: 'zh' }, { lang: 'en-US', field: 'en' }]) {
  const p = path.join(ROOT, 'EasyMovie.Client', 'Strings', `Strings.${d.lang}.xaml`);
  let text = fs.readFileSync(p, 'utf8');
  const add = [];
  for (const r of dictRows) {
    if (text.includes(`x:Key="${r.key}"`)) continue;
    add.push(`    <sys:String x:Key="${r.key}">${escapeXml(r[d.field])}</sys:String>`);
  }
  if (add.length) {
    const block = `\n    <!-- 来自 ${path.basename(spec.file)} -->\n` + add.join('\n');
    text = text.replace(/\n<\/ResourceDictionary>/, block + '\n</ResourceDictionary>');
    fs.writeFileSync(p, text);
  }
  summary.push(`${d.lang} +${add.length}`);
}
console.log('词典：' + summary.join('，'));

const total = results.reduce((s, r) => s + r.hits, 0);
console.log(`\n替换 ${total} 处：`);
for (const r of results) {
  console.log(`  ${String(r.id).padEnd(48)} ${r.hits === 0 ? '!! 0 命中' : r.hits + ' 处'}`);
}
const zero = results.filter(r => r.hits === 0);
if (zero.length) console.log(`\n需人工确认（0 命中）：${zero.map(z => z.id).join('；')}`);

function escapeXml(s) {
  return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}
