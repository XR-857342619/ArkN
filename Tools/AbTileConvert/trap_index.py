"""地图装置（Trap / 场地装置）索引：扫描官方 AB 里的 trap 资源，建立「装置名 → 资源」清单。

**为什么单独做**：场地装置是在关卡里由 `predefines` / `runes` 运行时生成的，**不在场景 AB 的
MeshRenderer 里**，所以按「场景切块」那条线根本扫不到（危朽 / 崩解 / 赘生甲壳 / 摄影机都是这样）。

官方 AB 的统一入口：

    <AB>/arts/maps/common/trap/                 ← 通用装置（编号包 trap_<NN>.ab + 具名目录 skin_* / s_*）
    <AB>/arts/maps/<主题>/trap/                 ← 主题专属装置（如 map_lm_center/trap/trap_crsbow.*）
    包内地址：dyn/arts/maps/common/trap/<名>/<名>.fbx 与同名 .mat / .tga

数据侧对照（ArknightsGameData）：
    levels/<family>/<level>.json 的 predefines / runes：`alias` = `trap_156_dsshell#1`
    excel/roguelike_topic_table.json details.<topic>.traps：itemId → trapId（肉鸽主动道具）

用法：
    python -B -X utf8 Tools/AbTileConvert/trap_index.py --ab-root "<AB>" --out trap_index.json
    python -B -X utf8 Tools/AbTileConvert/trap_index.py --ab-root "<AB>" --find dsshell
"""
from __future__ import annotations

import argparse
import collections
import json
import os
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent
AB_ROOT = Path("D:/Program Files/Hypergryph Launcher/games/Arknights/Arknights_Data/StreamingAssets/AB/Windows")
OUT = HERE / "trap_index.json"


def trap_roots(ab_root):
    """所有 trap 资源根：arts/maps/common/trap + 各主题的 arts/maps/<主题>/trap（去重）。"""
    ab_root = Path(ab_root)
    maps = ab_root / "arts/maps"
    roots = []
    if maps.is_dir():
        roots = [p / "trap" for p in sorted(maps.iterdir()) if (p / "trap").is_dir()]
    common = maps / "common/trap"
    if common.is_dir() and common not in roots:
        roots.insert(0, common)
    seen, out = set(), []
    for r in roots:
        key = str(r.resolve()).lower()
        if key not in seen:
            seen.add(key); out.append(r)
    return out


def scan_file(path):
    import abio
    env = abio.load(path)
    names, types = [], collections.Counter()
    for o in env.objects:
        types[o.type.name] += 1
        if o.type.name == "AssetBundle":
            try:
                names += [c[0] for c in o.read().m_Container]
            except Exception:  # noqa: BLE001
                pass
    return names, dict(types)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--ab-root", type=Path, default=AB_ROOT)
    ap.add_argument("--out", type=Path, default=OUT)
    ap.add_argument("--find", help="按关键字查装置名")
    args = ap.parse_args()

    entries = {}
    for root in trap_roots(args.ab_root):
        for dp, _dn, fn in os.walk(root):
            for f in sorted(fn):
                if not f.endswith(".ab"):
                    continue
                path = Path(dp) / f
                try:
                    names, types = scan_file(path)
                except Exception as e:                       # noqa: BLE001
                    print("skip", path.name, e)
                    continue
                for address in names:
                    # dyn/arts/maps/common/trap/<name>/<name>.fbx
                    parts = address.split("/")
                    if len(parts) < 2:
                        continue
                    name = parts[-2] if parts[-1].startswith(name_of(parts[-2])) else parts[-1]
                    key = f"{parts[-2]}" if len(parts) >= 2 else name
                    rec = entries.setdefault(key, dict(trap=key, addresses=set(), files=set(),
                                                       materials=set(), textures=set()))
                    rec["addresses"].add(address)
                    rec["files"].add(str(path.relative_to(args.ab_root)))
                    if address.endswith(".mat"):
                        rec["materials"].add(parts[-1].rsplit(".", 1)[0])
                    if address.endswith((".tga", ".png", ".psd")):
                        rec["textures"].add(parts[-1].rsplit(".", 1)[0])

    out = []
    skip = {"materials", "texture", "textures"}
    for key, rec in sorted(entries.items()):
        if key.strip().lower() in skip:
            continue
        out.append(dict(trap=key, files=sorted(rec["files"]), addresses=sorted(rec["addresses"]),
                        materials=sorted(rec["materials"]), textures=sorted(rec["textures"])))
    args.out.write_text(json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"{args.out}: {len(out)} 个装置条目（来自 {len(trap_roots(args.ab_root))} 个 trap 根）")

    if args.find:
        pat = re.compile(args.find, re.I)
        for rec in out:
            if pat.search(rec["trap"]) or any(pat.search(a) for a in rec["addresses"]):
                print(" ", rec["trap"], "<-", rec["files"][0] if rec["files"] else "?")
                for a in rec["addresses"][:3]:
                    print("     ", a)


def name_of(segment):
    return segment


if __name__ == "__main__":
    main()
