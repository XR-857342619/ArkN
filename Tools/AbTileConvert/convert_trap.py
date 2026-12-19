"""地图装置（Trap）3D 模型提取 —— 与地块皮肤同一套输出格式。

装置在场景 AB 里没有（运行时由关卡 `predefines` / `runes` 生成），资源入口是
`arts/maps/common/trap/`（+ `arts/maps/<主题>/trap/`），见 `trap_index.py`。
**只处理 3D 模型**；装置特效（`battle/prefabs/effects/trap.*.ab`）交由 ArkFx（Docs/24 待办）。

输出（默认 `Library/SkinAudit/abtile-devices/<分组>/<装置名>/`）：
    models/*.json · art.json · textures/*.png · bake.json · report.json · preview/sheet.png

命名与地块对齐：`Tile_Devices<分组><装置名>_001` / 显示名 `装置·<装置名>`。

用法：
    python -B -X utf8 Tools/AbTileConvert/convert_trap.py --trap trap_156_dsshell
    python -B -X utf8 Tools/AbTileConvert/convert_trap.py --trap all --preview
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import abio        # noqa: E402
import materials   # noqa: E402
import naming      # noqa: E402
import scene       # noqa: E402

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
AB_ROOT = Path("D:/Program Files/Hypergryph Launcher/games/Arknights/Arknights_Data/StreamingAssets/AB/Windows")
INDEX = HERE / "trap_index.json"
OUT_ROOT = REPO / "Library/SkinAudit/abtile-devices"


def load_ab_index():
    cache = REPO / "Library/SkinAudit/cab_index_maps.json"
    return abio.index_providers([AB_ROOT / "arts/maps", AB_ROOT / "shaders"], cache=cache)


def container_go_ids(env, trap):
    """AssetBundle 的 m_Container：`.../<trap>/<trap>.fbx` 地址 → 资产的 pathID（通常是 GameObject）。

    有些装置包里的 GameObject 名与 trap 名并不一致（例：`s_boosrush_recorder` → `S_Recorder_trap`），
    靠名字匹配不到，但容器地址是权威映射。
    """
    out = []
    key = "/" + trap.lower() + "/"
    for o in env.objects:
        if o.type.name != "AssetBundle":
            continue
        try:
            entries = o.read().m_Container
        except Exception:
            continue
        for name, info in entries:
            if key not in name.lower() or not name.lower().endswith(".fbx"):
                continue
            asset = info[1] if isinstance(info, (list, tuple)) else getattr(info, "asset", None)
            pid = getattr(asset, "m_PathID", None)
            if pid is None and isinstance(asset, dict):
                pid = asset.get("m_PathID")
            if pid:
                out.append(int(pid))
    return out


def belongs(sd, go, trap):
    """渲染器是否属于目标装置：沿父链看有没有名字命中的节点（编号包一包多装置）。"""
    cur, depth, want = go, 0, trap.lower()
    while cur and depth < 32:
        name = sd.go_name.get(cur, "").lower()
        if name == want or name == "trap_" + want or want in name:
            return True
        t = sd.transform.get(cur)
        if not t:
            break
        father = t.get("m_Father", {}).get("m_PathID", 0)
        cur, depth = sd.transform_go.get(father), depth + 1
    return False


def ancestor_ids(sd, go):
    """从渲染器往上走一遍，返回祖先链上的 GameObject pathID。"""
    out, cur, depth = [], go, 0
    while cur and depth < 32:
        out.append(cur)
        t = sd.transform.get(cur)
        if not t:
            break
        cur, depth = sd.transform_go.get(t.get("m_Father", {}).get("m_PathID", 0)), depth + 1
    return out


def collect(sd, lib, used_mats, trap, go_ids=()):
    """目标装置的 MeshRenderer → 世界空间顶点 + 材质槽。"""
    positions, normals, uvs, slots = [], [], [], []
    offset = 0
    for r in sd.renderers:
        go = r["go"]
        if trap and not (belongs(sd, go, trap) or (go_ids and set(ancestor_ids(sd, go)) & set(go_ids))):
            continue
        mesh = sd.mesh_arrays(sd.mesh_of_go.get(go))
        if mesh is None:
            continue
        m = sd.world_matrix(go)
        pos = mesh["pos"].astype(np.float64) @ m[:3, :3].T + m[:3, 3]
        nrm = mesh["normal"].astype(np.float64) if mesh["normal"] is not None else None
        if nrm is not None:
            nrm = nrm @ np.linalg.inv(m[:3, :3]).T
            nrm /= np.linalg.norm(nrm, axis=1, keepdims=True).clip(min=1e-8)
        uv = mesh["uv"].astype(np.float64) if mesh["uv"] is not None else np.zeros((len(pos), 2))
        # 官方是 Z-up → Unity Y-up
        pos = pos[:, [0, 2, 1]] * np.array([1.0, -1.0, 1.0])
        if nrm is not None:
            nrm = nrm[:, [0, 2, 1]] * np.array([1.0, -1.0, 1.0])
        positions.append(pos)
        normals.append(nrm if nrm is not None else np.tile([0.0, 1.0, 0.0], (len(pos), 1)))
        uvs.append(uv)

        exts = r["externals"]
        mats = r["tree"].get("m_Materials", [])
        for j, sub in enumerate(mesh["submeshes"]):
            ptr = mats[j] if j < len(mats) else None
            name = "?"
            if ptr is not None:
                fid = ptr.get("m_FileID", 0)
                cab = r.get("cab") if fid == 0 else (exts[fid - 1] if fid <= len(exts) else None)
                info = lib.material(cab, ptr["m_PathID"]) if cab else None
                if info:
                    name = info["name"]
                    used_mats[(cab, ptr["m_PathID"])] = info
            slots.append(dict(slot=len(slots), material=name,
                              indices=(sub["triangles"].astype(np.int64) + offset).ravel().tolist()))
        offset += len(pos)
    if not positions:
        return None
    return dict(positions=np.vstack(positions), normals=np.vstack(normals), uv=np.vstack(uvs),
                slots=slots)


def export_art(lib, out_dir, used_mats):
    art, tdir = [], out_dir / "textures"
    tdir.mkdir(parents=True, exist_ok=True)
    for _key, info in used_mats.items():
        entry = dict(name=info["name"], shader=info["shader"], keywords=info["keywords"],
                     floats=info["floats"], colors=info["colors"], textures={})
        for slot, t in info["textures"].items():
            tinfo = lib.texture_info(t["cab"], t["path_id"])
            if tinfo is None:
                continue
            fname = f"{info['name']}__{slot.strip('_')}.png"
            normal = slot in ("_BumpMap", "_BumpMapDetail", "_DetailNormalMap")
            lib.export_texture(t["cab"], t["path_id"], tdir / fname, fix_normal=normal)
            entry["textures"][slot] = dict(file=fname, **tinfo, scale=t["scale"], offset=t["offset"])
        art.append(entry)
    (out_dir / "art.json").write_text(json.dumps(art, ensure_ascii=False, indent=1), encoding="utf-8")
    return art


def convert_one(entry, lib, group, out_root, preview=False, normalize=True):
    trap = entry["trap"]
    out = out_root / group / trap
    used_mats, parts = {}, []
    for rel in entry["files"]:
        ab = AB_ROOT / rel
        if not ab.exists():
            continue
        env = abio.load(ab)
        sd = scene.SceneData(env)
        go_ids = container_go_ids(env, trap)
        part = collect(sd, lib, used_mats, trap, go_ids)
        if part:
            parts.append(part)
    if not parts:
        print(f"  {trap}: 包里没有匹配到的 MeshRenderer（跳过，不建目录）")
        if out.exists() and not any(out.iterdir()):          # 清掉上一次跑出来的空壳
            out.rmdir()
        return None
    out.mkdir(parents=True, exist_ok=True)

    positions = np.vstack([p["positions"] for p in parts])
    normals = np.vstack([p["normals"] for p in parts])
    uv = np.vstack([p["uv"] for p in parts])
    slots, off = [], 0
    for p in parts:
        for s in p["slots"]:
            slots.append(dict(slot=len(slots), material=s["material"],
                              indices=[i + off for i in s["indices"]]))
        off += len(p["positions"])

    # 归一化：XZ 居中对齐、底面贴 y=0、最长水平边缩到 1 格（与地块同尺度），保持长宽比
    lo, hi = positions.min(0), positions.max(0)
    raw_size = (hi - lo).tolist()
    scale = 1.0
    if normalize:
        scale = 1.0 / max(float(raw_size[0]), float(raw_size[2]), 1e-6)
        positions[:, 0] -= (lo[0] + hi[0]) / 2
        positions[:, 2] -= (lo[2] + hi[2]) / 2
        positions[:, 1] -= lo[1]
        positions *= scale

    art = export_art(lib, out_dir=out, used_mats=used_mats)
    if not art:
        print(f"  {trap}: 材质解析不到（不在 arts/maps 索引里），跳过，不建目录")
        shutil.rmtree(out, ignore_errors=True)
        return None
    names = {a["name"] for a in art}
    for s in slots:
        if s["material"] not in names:
            s["material"] = art[0]["name"]

    pascal = naming.pascal(trap)
    model_id = "trap_001"
    model_name = f"Tile_Devices{group}{pascal}_001"
    model = dict(id=model_id, kind="trap", name=model_name, displayName=f"装置·{trap}",
                 hash=model_id, positions=np.round(positions, 6).tolist(),
                 normals=np.round(normals, 6).tolist(), uv=np.round(uv, 6).tolist(),
                 slots=slots, source=trap)
    mdir = out / "models"
    mdir.mkdir(exist_ok=True)
    for stale in mdir.glob("*.json"):
        stale.unlink()
    (mdir / f"{model_id}.json").write_text(json.dumps(model, ensure_ascii=False), encoding="utf-8")

    tris = sum(len(s["indices"]) for s in slots) // 3
    report = dict(trap=trap, group=group, files=entry["files"], addresses=entry["addresses"][:6],
                  models=1, tris=tris, materials=[a["name"] for a in art],
                  rawSize=[round(v, 3) for v in raw_size], scale=round(scale, 6),
                  naming=dict(packId=f"devices_{group.lower()}_{re.sub(r'[^a-z0-9]+', '_', trap.lower())}"[:48],
                              scene=trap, theme=None, themeCn=None,
                              group=dict(groupId=group, groupName=group, groupShort=group),
                              names=[dict(id=model_id, name=model_name,
                                          displayName=model["displayName"])]))
    (out / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=1), encoding="utf-8")
    import emit_bake
    emit_bake.emit(out)
    print(f"  {trap}: {tris} 三角, 材质 {report['materials']} -> {out}")
    if preview:
        import preview
        preview.sheet(out)
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--trap", required=True, help="装置名（trap_index.json 的 trap 字段）或 all / 正则")
    ap.add_argument("--group", default="Common", help="分组（对应 Devices/<分组>/）")
    ap.add_argument("--out", type=Path, default=OUT_ROOT)
    ap.add_argument("--preview", action="store_true")
    ap.add_argument("--no-normalize", action="store_true", help="保留原始尺寸（默认归一到单格）")
    args = ap.parse_args()

    index = json.loads(INDEX.read_text(encoding="utf-8"))
    lib = materials.MaterialLibrary(load_ab_index())
    if args.trap == "all":
        picked = index
    else:
        picked = [e for e in index if e["trap"] == args.trap] or \
                 [e for e in index if re.search(args.trap, e["trap"], re.I)]
    print(f"装置 {len(picked)} 个 -> {args.out}")
    ok = fail = 0
    for entry in picked:
        try:
            r = convert_one(entry, lib, args.group, args.out, preview=args.preview,
                            normalize=not args.no_normalize)
            ok += 1 if r else 0
            fail += 0 if r else 1
        except Exception as e:                                   # noqa: BLE001
            fail += 1
            print(f"  {entry['trap']}: 失败 {type(e).__name__}: {e}")
    print(f"完成：成功 {ok}，跳过/失败 {fail}")


if __name__ == "__main__":
    main()
