"""探针：看场景 AB 里 MeshRenderer 的尺寸与材质分布，用来校准分类与筛选规则。"""
from __future__ import annotations

import argparse
import collections
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import abio        # noqa: E402
import materials   # noqa: E402
import scene       # noqa: E402
import tiles       # noqa: E402

AB_ROOT = Path("D:/Program Files/Hypergryph Launcher/games/Arknights/Arknights_Data/StreamingAssets/AB/Windows")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("scene", type=Path)
    ap.add_argument("--ab-root", type=Path, default=AB_ROOT)
    ap.add_argument("--top", type=int, default=8)
    args = ap.parse_args()

    ours = Path(__file__).resolve().parents[2]
    cache = ours / "Library/SkinAudit/cab_index_maps.json"
    index = abio.index_providers(
        [args.ab_root / "arts/maps", args.ab_root / "shaders"], cache=cache)
    lib = materials.MaterialLibrary(index)

    sd = scene.SceneData(abio.load(args.scene))
    lib.add_env(sd.env)
    kinds = collections.Counter()
    mats_by_kind = collections.defaultdict(collections.Counter)
    rows = []
    unresolved = empty = embedded = 0
    for b in sd.blocks():
        part = tiles.slice_block(b)
        if part is None:
            continue
        c = tiles.classify(part)
        kinds[c["kind"]] += 1
        names = []
        for m in b["materials"]:
            if not m["path_id"]:
                empty += 1
                continue
            info = lib.material(m["cab"], m["path_id"]) if m["cab"] else None
            if info is None:
                unresolved += 1
                names.append("?" + (m["cab"] or "local")[:12])
            else:
                embedded += int(lib.is_embedded(m["cab"]))
                names.append(info["name"])
        for n in names:
            mats_by_kind[c["kind"]][n] += 1
        rows.append((c["kind"], b["name"], names, c["size"], c["min_y"], c["max_y"]))
    print(f"{args.scene.name}: renderers={len(sd.renderers)} blocks={len(rows)} kinds={dict(kinds)} unresolved_mat={unresolved} embedded_mat={embedded} empty_mat={empty}")
    for kind in ("ground", "high", "decor", "multi"):
        print(f"  [{kind}] 材质:", dict(mats_by_kind[kind].most_common(6)))
    for r in rows[: args.top]:
        print("   ", r)


if __name__ == "__main__":
    main()
