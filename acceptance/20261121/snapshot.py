"""GUI 播放验收的库状态快照工具（只读）。

用法：
    python acceptance_snapshot.py before
    python acceptance_snapshot.py after

输出：验收证据目录 acceptance/20261121/ 下带标签的 JSON 快照。
改动只发生在真实库被 GUI 播放写入之后；本脚本绝不写库。

快照内容：
  - 每部电影的 WatchStatus / WatchDate / IsFavorite / Notes / Rating
  - 每部电影海报的 SHA256 + 长度（证明"窄列写入不清海报"）
  - WatchLogs 全量（用于对比"当日是否只加一条"）
"""
import hashlib
import json
import os
import sqlite3
import sys
from datetime import datetime

DB = r"C:/Users/10638/AppData/Local/EasyMovie/EasyMovie.db"
OUT_DIR = r"D:/project/EasyMovie/acceptance/20261121"


def blob_sha(b):
    return hashlib.sha256(b).hexdigest() if b else None


def main():
    label = sys.argv[1] if len(sys.argv) > 1 else "snapshot"
    if label not in ("before", "after"):
        raise SystemExit("用法: python acceptance_snapshot.py before|after")

    con = sqlite3.connect(f"file:{DB}?mode=ro", uri=True)
    con.row_factory = sqlite3.Row

    movies = {}
    for r in con.execute(
        """SELECT Id, Title, WatchStatus, WatchDate, IsFavorite, Notes, Rating,
                  length(PosterData) AS PosterLen, PosterData
           FROM Movies ORDER BY Id"""
    ):
        poster = r["PosterData"]
        movies[str(r["Id"])] = {
            "Title": r["Title"],
            "WatchStatus": r["WatchStatus"],
            "WatchDate": r["WatchDate"],
            "IsFavorite": r["IsFavorite"],
            "Notes": r["Notes"],
            "Rating": r["Rating"],
            "PosterLen": r["PosterLen"],
            "PosterSha256": blob_sha(poster),
        }

    logs = [dict(r) for r in con.execute(
        "SELECT Id, MovieId, WatchDate, CreatedAt FROM WatchLogs ORDER BY Id"
    )]
    con.close()

    snap = {
        "label": label,
        "captured_at": datetime.now().isoformat(timespec="seconds"),
        "db_mtime": datetime.fromtimestamp(os.path.getmtime(DB)).isoformat(timespec="seconds"),
        "movie_count": len(movies),
        "watchlog_count": len(logs),
        "movies": movies,
        "watchlogs": logs,
    }

    os.makedirs(OUT_DIR, exist_ok=True)
    path = os.path.join(OUT_DIR, f"{label}.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(snap, f, ensure_ascii=False, indent=1)

    print(f"[{label}] 已写入 {path}")
    print(f"  Movies={len(movies)}  WatchLogs={len(logs)}  db_mtime={snap['db_mtime']}")


if __name__ == "__main__":
    main()
