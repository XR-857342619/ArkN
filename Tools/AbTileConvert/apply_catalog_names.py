"""把「章节/活动前缀」写进内置皮肤索引（Assets/Resources/TileSkinCatalog.json）。

规则与 naming.py 一致：`<章节/活动简称>·<主题中文>·<分类><NNN>`。
内置主题 → 章节/活动的归属来自场景扫描结果（素材目录与场景引用）：

  Flowersea / Treesea / GoldenForest / Universesea / Legacy  → rogue_6「沉沦者的黑流树海」
  Street / Funeral                                            → act54side「月行水上」（通学路 / 殡仪堂）
  Trap                                                        → 暂无归属，保持原名

`id` / `name` / `theme` / `path` / `address` **一律不动**：id 是存档协议，name/address 绑着
Addressables，改它们要重新标记并迁移 old address。这里只改用户可见前缀 + 补 group 字段。

用法：
    python -B -X utf8 Tools/AbTileConvert/apply_catalog_names.py            # 预览
    python -B -X utf8 Tools/AbTileConvert/apply_catalog_names.py --apply    # 写回
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
CATALOG = REPO / "Assets/Resources/TileSkinCatalog.json"
STAGE_NAMES = HERE / "stage_names.json"
INVENTORY = REPO / "Docs/开发者文档/地块皮肤盘点表.md"

# 内置主题 -> 章节/活动（由场景扫描确认；见 Docs/34 §9）
THEME_GROUP = {
    "Flowersea": "rogue_6", "Treesea": "rogue_6", "GoldenForest": "rogue_6",
    "Universesea": "rogue_6", "Legacy": "rogue_6",
    # act54side「月行水上」：zone1 = 通学路（street）、zone2 = 殡仪堂（funeral）
    "Street": "act54side", "Funeral": "act54side",
}


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--apply", action="store_true", help="写回 TileSkinCatalog.json 与盘点表")
    args = ap.parse_args()

    catalog = json.loads(CATALOG.read_text(encoding="utf-8-sig"))
    stages = json.loads(STAGE_NAMES.read_text(encoding="utf-8"))
    groups = {}
    for info in stages.values():
        groups[info["groupId"]] = dict(name=info["groupName"],
                                       short=info.get("groupShort") or info["groupName"])

    changed, kept, rename_map = 0, 0, {}
    for entry in catalog["entries"]:
        theme = entry["theme"]
        gid = THEME_GROUP.get(theme)
        display = entry["displayName"]
        if not gid:
            kept += 1
            rename_map[entry["name"]] = display
            continue
        g = groups.get(gid, dict(name=gid, short=gid))
        entry["group"] = gid
        entry["groupName"] = g["name"]
        entry["groupShort"] = g["short"]
        # 原显示名第一段就是主题中文（花海/树海/金色森林…），直接在前面加章节/活动前缀
        new_display = display if display.startswith(g["short"] + "·") else g["short"] + "·" + display
        if new_display != display:
            changed += 1
            rename_map[entry["name"]] = new_display
            entry["displayName"] = new_display
        else:
            rename_map[entry["name"]] = display

    print(f"内置 {len(catalog['entries'])} 条：改前缀 {changed}，保持不变 {kept}")
    for entry in catalog["entries"][:0]:
        pass
    samples = [(e["name"], e["displayName"]) for e in catalog["entries"] if e.get("group")][:5]
    print("  样例:", samples)

    if not args.apply:
        print("（预览模式，加 --apply 写回）")
        return
    CATALOG.write_text(json.dumps(catalog, ensure_ascii=False, indent=1), encoding="utf-8")
    print("已写回", CATALOG)

    # 盘点表的「显示名」列同步：找到规范名列，改它前一列
    if INVENTORY.exists():
        lines = INVENTORY.read_text(encoding="utf-8").splitlines()
        out, n = [], 0
        for line in lines:
            if line.startswith("|") and "`Tile_" in line:
                cells = line.split("|")
                for i, cell in enumerate(cells):
                    name = cell.strip().strip("`")
                    if name in rename_map and i > 0:
                        if cells[i - 1].strip() != rename_map[name]:
                            cells[i - 1] = " " + rename_map[name] + " "
                            n += 1
                        break
                line = "|".join(cells)
            out.append(line)
        INVENTORY.write_text("\n".join(out) + "\n", encoding="utf-8")
        print(f"盘点表显示名同步 {n} 行 -> {INVENTORY}")


if __name__ == "__main__":
    main()
