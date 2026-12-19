"""验证：同一活动/章节下的关卡是否复用同一套地块模型（决定能否「按风格整套导出」）。

做法：对某个 groupId（stage_names.json 的 `groupId`，如 rogue_6 / act17side / main_9）
按顺序抽 N 个关卡跑 `convert.py`，读取每个关卡产出的模型几何指纹 `hash` 与主题 `naming.theme`，
统计：

    · 该章节实际用到几种主题（地图风格）
    · 各关卡模型的并集 / 去重率（复用程度）
    · 每多跑一关新增多少模型（饱和曲线）

用法：
    python -B -X utf8 Tools/AbTileConvert/verify_reuse.py --group rogue_6 --group act17side --limit 12
    python -B -X utf8 Tools/AbTileConvert/verify_reuse.py --group main_9 --limit 8 --json out.json
"""
from __future__ import annotations

import argparse
import collections
import json
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
AB_ROOT = Path("D:/Program Files/Hypergryph Launcher/games/Arknights/"
               "Arknights_Data/StreamingAssets/AB/Windows")
TMP = REPO / "Library/SkinAudit/_reuse"
PY = sys.executable


def scenes_of_group(group):
    stages = json.loads((HERE / "stage_names.json").read_text(encoding="utf-8"))
    out = []
    for scene, info in stages.items():
        if info.get("groupId") != group:
            continue
        ab = next(iter((AB_ROOT / "scenes").rglob(scene + ".ab")), None)
        if ab is not None:
            out.append((scene, ab))
    return sorted(out)


def convert(scene, ab):
    out = TMP / scene
    if not (out / "models").exists():
        cmd = [PY, "-B", "-X", "utf8", str(HERE / "convert.py"), "--scene", str(ab), "--out", str(out)]
        r = subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT)
        if r.returncode:
            return None
    report = json.loads((out / "report.json").read_text(encoding="utf-8")) if (out / "report.json").exists() else {}
    hashes = []
    for f in (out / "models").glob("*.json"):
        m = json.loads(f.read_text(encoding="utf-8"))
        hashes.append(m.get("hash") or m["id"])
    return dict(theme=(report.get("naming") or {}).get("theme"), hashes=hashes,
                pack=(report.get("naming") or {}).get("packId"))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--group", action="append", default=[])
    ap.add_argument("--limit", type=int, default=10)
    ap.add_argument("--json", type=Path)
    args = ap.parse_args()
    groups = args.group or ["rogue_6"]
    TMP.mkdir(parents=True, exist_ok=True)
    result = {}
    for group in groups:
        scenes = scenes_of_group(group)[: args.limit]
        if not scenes:
            print(f"{group}: 没有可用关卡")
            continue
        seen, themes, per_scene, curve, where = set(), collections.Counter(), [], [], collections.defaultdict(list)
        for i, (scene, ab) in enumerate(scenes, 1):
            info = convert(scene, ab)
            if info is None:
                print(f"  {scene}: 转换失败，跳过")
                continue
            themes[info["theme"]] += 1
            hs = set(info["hashes"])
            new = hs - seen
            seen |= hs
            per_scene.append(len(hs))
            curve.append((scene, len(hs), len(new), len(seen)))
            for h in hs:
                where[h].append(scene)
        total = sum(per_scene)
        uniq = len(seen)
        print(f"\n=== {group}：抽 {len(per_scene)} 关 ===")
        print(f"  主题分布: {dict(themes)}")
        print(f"  各关模型数: {per_scene}")
        print(f"  并集 {uniq} 个 · 逐关累计 {total} 个 · 复用率 {1 - uniq / max(total, 1):.1%}")
        print("  饱和曲线（累计去重）：" + " → ".join(str(c[3]) for c in curve))
        shared = sorted(where.items(), key=lambda kv: -len(kv[1]))[:5]
        print("  出现最多的模型（覆盖关卡数）: " + ", ".join(f"{h.split('_')[0]}:{len(v)}关" for h, v in shared))
        result[group] = dict(scenes=len(per_scene), themes=dict(themes), per_scene=per_scene,
                             union=uniq, total=total, curve=[list(c) for c in curve],
                             top_shared=[(h, len(v)) for h, v in shared])
    if args.json:
        args.json.write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
        print("\n写出:", args.json)


if __name__ == "__main__":
    main()
