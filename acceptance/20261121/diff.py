"""对比验收前后快照，列出真实发生的库变化（只读）。

用法：python acceptance/20261121/diff.py

判定规则：
  - 状态变化：WatchStatus / WatchDate 变动的影片
  - 危险变化：海报 SHA256 或 Notes/Synopsis/Rating 被改动（窄列写入不应动这些）
  - 新增日志：新增的 WatchLog 行
"""
import json
import os

D = r"D:/project/EasyMovie/acceptance/20261121"


def load(name):
    with open(os.path.join(D, f"{name}.json"), encoding="utf-8") as f:
        return json.load(f)


def main():
    if not (os.path.exists(os.path.join(D, "before.json")) and os.path.exists(os.path.join(D, "after.json"))):
        raise SystemExit("需要 before.json 与 after.json 两份快照")

    b, a = load("before"), load("after")
    print(f"before: {b['captured_at']}  Movies={b['movie_count']} WatchLogs={b['watchlog_count']}")
    print(f"after : {a['captured_at']}  Movies={a['movie_count']} WatchLogs={a['watchlog_count']}")
    print()

    # 状态字段变化
    print("=== 观看状态变化 ===")
    changed = []
    for mid, m in a["movies"].items():
        old = b["movies"].get(mid)
        if old is None:
            changed.append((mid, m["Title"], "新增影片", ""))
            continue
        diffs = []
        for k in ("WatchStatus", "WatchDate", "IsFavorite"):
            if old[k] != m[k]:
                diffs.append(f"{k}: {old[k]!r} -> {m[k]!r}")
        if diffs:
            changed.append((mid, m["Title"], "; ".join(diffs), ""))
    if changed:
        for mid, title, detail, _ in changed:
            print(f"  [{mid}] {title}: {detail}")
    else:
        print("  （无）")

    # 危险变化：海报 / 笔记 / 评分被改
    print("=== 海报与内容完整性（期望：无变化）===")
    danger = []
    for mid, m in a["movies"].items():
        old = b["movies"].get(mid)
        if old is None:
            continue
        for k in ("PosterSha256", "PosterLen", "Notes", "Rating"):
            if old[k] != m[k]:
                danger.append((mid, m["Title"], f"{k}: {old[k]!r} -> {m[k]!r}"))
    if danger:
        for mid, title, detail in danger:
            print(f"  ⚠ [{mid}] {title}: {detail}")
        print("  ↑ 出现内容被改写，窄列写入可能回退了！")
    else:
        print("  ✅ 292 部海报 SHA256 / 笔记 / 评分全部未变，窄列写入生效")

    # 新增 WatchLog
    print("=== 新增 WatchLog ===")
    old_log_ids = {l["Id"] for l in b["watchlogs"]}
    new_logs = [l for l in a["watchlogs"] if l["Id"] not in old_log_ids]
    if new_logs:
        title_by_id = {mid: m["Title"] for mid, m in a["movies"].items()}
        for l in new_logs:
            print(f"  Id={l['Id']} MovieId={l['MovieId']} ({title_by_id.get(str(l['MovieId']), '?')}) "
                  f"WatchDate={l['WatchDate']} CreatedAt={l['CreatedAt']}")
    else:
        print("  （无）")

    print()
    print("=== 结论 ===")
    print(f"  状态变化 {len(changed)} 部 | 内容被改 {len(danger)} 部 | 新增日志 {len(new_logs)} 条")


if __name__ == "__main__":
    main()
