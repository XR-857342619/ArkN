"""整理 Assets/Bundles/CustomizationModel 下的内置皮肤目录（地块 + 装置）。

旧结构（按来源/工具命名，看不出功能）：

    DungeonTile/Battle.prefab … Tower.prefab          肉鸽节点（保持根目录不动）
    DungeonTile/Materials/material/map_*/res/texture   共享贴图
    DungeonTile/blender/54/54/{street,funeral}/…       act54side 的地块（「54/54」看不出含义）
    DungeonTile/blender/ro6/{flowersea/Prefabs,goldensea,treesea/done,done2,universesea}/…
    DungeonTile/blender/trap/{交接符文,危朽,崩解,摄影机,赘生甲壳}/…   地图装置 + 源模型

新结构（和皮肤索引的分类一致：域 / 章节·活动 / 主题）：

    DungeonTile/Terrain/<Rogue6|Act54side>/<Flowersea|GoldenForest|Treesea|Universesea|Street|Funeral>/*.prefab
    DungeonTile/Devices/Common/<装置名>/*            地图装置（prefab + 源模型 + 材质贴图）
    DungeonTile/Shared/{Meshes,Materials,Textures}/…  共用网格/材质/贴图
    DungeonTile/Battle.prefab … Tower.prefab         肉鸽节点（地址 DungeonTile/Battle 不变）

只移动文件 + .meta（GUID 不变，prefab 引用照旧），同时更新：
  TileSkinCatalog.json 的 path/address（旧地址追加进 legacyAddresses）
  Addressables 组里的 m_Address
  本脚本可重复执行（幂等）。

用法：
    python -B -X utf8 Tools/AbTileConvert/reorg_dungeon_tile.py           # 预览
    python -B -X utf8 Tools/AbTileConvert/reorg_dungeon_tile.py --apply
"""
from __future__ import annotations

import argparse
import collections
import json
import os
import shutil
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
ROOT = REPO / "Assets/Bundles/CustomizationModel"
CATALOG = REPO / "Assets/Resources/TileSkinCatalog.json"
ADDR_DIR = REPO / "Assets/AddressableAssetsData/AssetGroups"

GROUP_PASCAL = {"rogue_6": "Rogue6", "act54side": "Act54side"}
THEME_PASCAL = {"Flowersea": "Flowersea", "GoldenForest": "GoldenForest", "Treesea": "Treesea",
                "Universesea": "Universesea", "Street": "Street", "Funeral": "Funeral"}

# 目录级规则（相对 DungeonTile；按顺序匹配，命中即用）
DIR_RULES = [
    ("blender/ro6/flowersea/Meshes", "Shared/Meshes/Flowersea"),
    ("blender/ro6/flowersea/Materials", "Shared/Materials/Flowersea"),
    ("Materials/material/map_goldnforest/res/texture", "Shared/Textures/GoldenForest"),
    ("Materials/material/map_treesea/res/texture", "Shared/Textures/Treesea"),
    ("Materials/material/map_universesea/res/texture", "Shared/Textures/Universesea"),
    ("blender/trap", "Devices/Common"),
    ("blender/54/54/street/交接符文", "Shared/Materials/Street/交接符文"),
    ("Materials", "Shared/Materials/Common"),
]


def pascal_group(entry):
    g = entry.get("group") or ""
    return GROUP_PASCAL.get(g, g.title().replace("_", "") if g else "Unknown")


def catalog_target(entry):
    """索引条目 → 新相对路径（相对 DungeonTile）。"""
    theme = entry["theme"]
    name = Path(entry["path"].replace("\\", "/")).name
    if theme == "Trap":
        sub = "Source" if entry["kind"] == "Model" else ""
        old = entry["path"].replace("\\", "/")
        # 保留原来的装置分组目录名（交接符文 / 危朽 / …）
        parts = old.split("/")
        trap_dir = parts[parts.index("trap") + 1] if "trap" in parts else "Misc"
        return f"Devices/Common/{trap_dir}/{name}"
    if theme not in THEME_PASCAL:
        return None
    return f"Terrain/{pascal_group(entry)}/{THEME_PASCAL[theme]}/{name}"


def dir_target(rel_dir, file_name):
    for prefix, target in DIR_RULES:
        if rel_dir == prefix or rel_dir.startswith(prefix + "/"):
            tail = rel_dir[len(prefix):].lstrip("/")
            return f"{target}/{tail}/{file_name}" if tail else f"{target}/{file_name}"
    return None


def collect_plan(catalog):
    """返回 [(旧绝对路径, 新绝对路径, 类型)]，类型 = catalog / shared。"""
    plan, missed = [], []
    by_old = {}
    for entry in catalog["entries"]:
        old = (REPO / entry["path"].replace("\\", "/")).resolve()
        by_old[str(old).lower()] = entry
    for f in sorted(ROOT.rglob("*")):
        if not f.is_file() or f.suffix == ".meta":
            continue
        rel = f.relative_to(ROOT).as_posix()
        entry = by_old.get(str(f.resolve()).lower())
        if entry is not None:
            tgt = catalog_target(entry)
        else:
            parts = rel.rsplit("/", 1)
            rel_dir, name = (parts[0], parts[1]) if len(parts) == 2 else ("", parts[0])
            tgt = dir_target(rel_dir, name)
        if tgt is None:
            missed.append(rel)
            continue
        plan.append((rel, tgt, "catalog" if entry is not None else "shared"))
    return plan, missed


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--apply", action="store_true")
    args = ap.parse_args()

    catalog = json.loads(CATALOG.read_text(encoding="utf-8-sig"))
    plan, missed = collect_plan(catalog)

    targets = collections.Counter(t for _o, t, _k in plan)
    conflicts = {t: n for t, n in targets.items() if n > 1}
    print(f"计划移动 {len(plan)} 个文件；未匹配规则 {len(missed)} 个；目标冲突 {len(conflicts)} 个")
    for m in missed[:12]:
        print("   未匹配:", m)
    for t, n in list(conflicts.items())[:10]:
        print("   冲突:", t, n)

    per_dir = collections.Counter(str(Path(t).parent) for t in targets)
    for d, n in sorted(per_dir.items()):
        print(f"   {n:4d}  -> {d}")
    if not args.apply:
        print("（预览，加 --apply 执行）")
        return
    if conflicts:
        raise SystemExit("有目标冲突，先修规则")

    moves = {old: tgt for old, tgt, _k in plan}
    for old_rel, tgt_rel in moves.items():
        src = ROOT / old_rel
        dst = ROOT / tgt_rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        if src.resolve() == dst.resolve():
            continue
        shutil.move(str(src), str(dst))
        meta_src = src.with_name(src.name + ".meta")
        if meta_src.exists():
            shutil.move(str(meta_src), str(dst.with_name(dst.name + ".meta")))

    # 清空目录
    for d in sorted([p for p in ROOT.rglob("*") if p.is_dir()], key=lambda p: -len(p.parts)):
        try:
            d.rmdir()
        except OSError:
            pass

    # 更新索引
    changed = 0
    for entry in catalog["entries"]:
        old_path = entry["path"].replace("\\", "/")
        rel = old_path.replace("Assets/Bundles/CustomizationModel/", "")
        if rel in moves:
            new_path = "Assets/Bundles/CustomizationModel/" + moves[rel]
            new_addr = new_path.rsplit(".", 1)[0]
            old_addr = entry.get("address", old_path.rsplit(".", 1)[0])
            legacy = entry.setdefault("legacyAddresses", [])
            if old_addr and old_addr != new_addr and old_addr not in legacy:
                legacy.append(old_addr)
            entry["path"] = new_path
            entry["address"] = new_addr
            changed += 1
    CATALOG.write_text(json.dumps(catalog, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"索引更新 {changed} 条 -> {CATALOG}")

    # 更新 Addressables 组里的 m_Address
    addr_changed = 0
    for asset in ADDR_DIR.glob("*.asset"):
        text = asset.read_text(encoding="utf-8", errors="ignore")
        orig = text
        for old_rel, tgt_rel in moves.items():
            old_addr = "Assets/Bundles/CustomizationModel/" + old_rel.rsplit(".", 1)[0]
            new_addr = "Assets/Bundles/CustomizationModel/" + tgt_rel.rsplit(".", 1)[0]
            if old_addr != new_addr and ("m_Address: " + old_addr) in text:
                text = text.replace("m_Address: " + old_addr, "m_Address: " + new_addr)
                addr_changed += 1
        if text != orig:
            asset.write_text(text, encoding="utf-8")
    print(f"Addressables 地址更新 {addr_changed} 条")


if __name__ == "__main__":
    main()
