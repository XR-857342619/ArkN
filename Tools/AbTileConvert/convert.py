"""官方关卡场景 AB → 地块皮肤包（通用转化工具）。

用法：
    python -B -X utf8 Tools/AbTileConvert/convert.py \
        --scene "<AB>/scenes/obt/roguelike/ro6/level_rogue6_5-1/level_rogue6_5-1.ab" \
        --out Library/SkinAudit/abtile/rogue6_5-1

产物：
    report.json      场景摘要 + 家族评分 + 命中/未命中的说明
    candidates.json  所有家族的评分表（人工确认 token 用）
    models/*.json    去重后的地块模型（kind / 顶点 / 槽位）
    art.json         用到的材质（属性 + 关键字 + 贴图槽）
    textures/*.png   贴图（法线已重建 Z）
"""
from __future__ import annotations

import argparse
import collections
import json
import re
import sys
import shutil
import tempfile
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import abio        # noqa: E402
import families    # noqa: E402
import materials   # noqa: E402
import scene       # noqa: E402
import tiles       # noqa: E402
import skin_registry
import emit_bake
import material_variants
import naming

AB_ROOT = Path("D:/Program Files/Hypergryph Launcher/games/Arknights/Arknights_Data/StreamingAssets/AB/Windows")
REPO = Path(__file__).resolve().parents[2]


def load_index(ab_root):
    import hashlib
    token = hashlib.sha256(str(ab_root.resolve()).encode()).hexdigest()[:16]
    cache = REPO / f"Library/SkinAudit/cab_index_maps_{token}.json"
    return abio.index_providers([ab_root / "arts/maps", ab_root / "shaders"], cache=cache)


def collect(scene_path):
    sd = scene.SceneData(abio.load(scene_path))
    rows = []
    for b in sd.blocks():
        part = tiles.slice_block(b)
        if part is None:
            continue
        rows.append((b, part, tiles.classify(part)))
    return sd, rows


def build_models(hit, aliases, art):
    """解析材质变体之后再按几何和槽位去重。"""
    originals = {a["name"]: a["sourceName"] for a in art}
    models, instances = {}, []
    for b, part, cls in hit:
        if cls["kind"] == "multi":
            continue
        refs = slot_refs(b, part)
        part = dict(part)
        part["slots"] = [dict(s, material=aliases[ref]) for s, ref in zip(part["slots"], refs)]
        pos, nrm = tiles.normalize(part, cls["kind"])
        raw_slots = [dict(s, material=originals[s["material"]]) for s in part["slots"]]
        original = tiles.model_id(cls["kind"], pos, nrm, part["uv"], raw_slots)
        mid = original if raw_slots == part["slots"] else tiles.rebind_id(original, part["slots"])
        models.setdefault(mid, dict(id=mid, sourceHash=original, kind=cls["kind"], positions=np.round(pos, 6).tolist(),
                                    normals=np.round(nrm, 6).tolist() if nrm is not None else None,
                                    uv=np.round(part["uv"], 6).tolist() if part["uv"] is not None else None,
                                    slots=part["slots"], source=b["name"]))
        instances.append(dict(object=b["name"], model=mid, kind=cls["kind"],
                              center=cls["center"], size=cls["size"]))
    return list(models.values()), instances


def slot_refs(block, part):
    for i, slot in enumerate(part["slots"]):
        index = slot.get("slot", i)
        ptr = block["materials"][index] if 0 <= index < len(block["materials"]) else {}
        cab, pid = ptr.get("cab"), ptr.get("path_id")
        if not cab or not pid:
            raise ValueError(f"{block['name']} 槽 {index} 缺少有效材质引用：{ptr}")
        yield cab, pid


def export_art(hit, lib, out_dir, scene_stem):
    """只解析实际导出的槽。在分配模型 ID 之前完成全部材质和贴图校验。"""
    sources = {}
    with tempfile.TemporaryDirectory(dir=out_dir) as tmp:
        for block, part, cls in hit:
            if cls["kind"] == "multi":
                continue
            for ref in slot_refs(block, part):
                if ref in sources:
                    continue
                info = lib.material(*ref)
                if not info:
                    raise ValueError(f"{block['name']} 无法解析材质 CAB/pathID={ref}")
                entry = dict(name=info["name"], embedded=lib.is_embedded(ref[0]),
                             shader=info["shader"], keywords=info["keywords"],
                             floats=info["floats"], colors=info["colors"], textures={})
                files = {}
                for slot, t in info["textures"].items():
                    tex = t["cab"], t["path_id"]
                    meta = lib.texture_info(*tex)
                    if meta is None:
                        if slot in emit_bake.TEX_SLOT:
                            raise ValueError(f"{info['name']} / {slot} 无法解析贴图 CAB/pathID={tex}")
                        continue
                    path = Path(tmp) / f"{len(sources)}_{len(files)}.png"
                    normal = slot in ("_BumpMap", "_BumpMapDetail", "_DetailNormalMap")
                    lib.export_texture(*tex, path, fix_normal=normal)
                    files[slot] = path
                    entry["textures"][slot] = dict(**meta, scale=t["scale"], offset=t["offset"])
                sources[ref] = entry, files
        aliases, entries, textures, defaults = material_variants.resolve(("scene", scene_stem), sources)
        tdir = out_dir / "textures"
        tdir.mkdir(exist_ok=True)
        for filename, path in textures.items():
            shutil.copyfile(path, tdir / filename)
    art = list(entries.values())
    (out_dir / "art.json").write_text(json.dumps(art, ensure_ascii=False, indent=1), encoding="utf-8")
    return aliases, art, defaults


def assign_scene(models, instances, scene_stem, theme, namer, defaults=None):
    by_hash = {m["id"]: m for m in models}
    assignments = skin_registry.allocate(("scene", scene_stem), by_hash, defaults=defaults)
    for fingerprint, model in by_hash.items():
        mid, _ = assignments[fingerprint]
        model["hash"] = fingerprint
        model["id"] = mid
        model["name"], model["displayName"] = namer.skin_names(scene_stem, theme, mid)
    for inst in instances:
        inst["model"] = assignments[inst["model"]][0]
    return namer.pack_id(scene_stem)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--scene", type=Path, required=True)
    ap.add_argument("--out", type=Path, required=True)
    ap.add_argument("--ab-root", type=Path, default=AB_ROOT)
    ap.add_argument("--family-regex", default=families.DEFAULT_TOKEN)
    ap.add_argument("--report-only", action="store_true", help="只出报告，不导出模型/贴图")
    ap.add_argument("--auto-extend", action="store_true", help="把按顶面平面补捞到的家族也算瓦片")
    ap.add_argument("--theme-input", action="store_true", help="只供章节合并时使用，允许源场景超过单包容量")
    ap.add_argument("--preview", action="store_true", help="导出后渲染切块预览图 preview/sheet.png")
    ap.add_argument("--high-threshold", default="auto",
                    help="ground/high 的厚度分界：数字，或 auto（按命中家族厚度两簇自动定，缺省）")
    args = ap.parse_args()

    out = args.out
    out.mkdir(parents=True, exist_ok=True)
    if not args.report_only:
        (out / "bake.json").unlink(missing_ok=True)
        (out / "report.json").unlink(missing_ok=True)
    sd, rows = collect(args.scene)
    lib = materials.MaterialLibrary(load_index(args.ab_root))
    # 场景自带材质（MeshRenderer 指向同包 <CAB>.sharedAssets，如 MT_Qcity2 / MT_SecretRoom）
    # 不在 arts/maps 索引里，只能从场景 env 里取，否则材质名会退化成 "?<pathID>" 并在 emit_bake 处报错。
    lib.add_env(sd.env)

    fams = families.group(rows)
    scored = []
    for fam, items in fams.items():
        s, detail = families.score(items)
        scored.append(dict(family=fam, score=s, matched=families.match(fam, args.family_regex),
                           **detail))
    scored.sort(key=lambda r: -r["score"])
    (out / "candidates.json").write_text(json.dumps(scored, ensure_ascii=False, indent=1), encoding="utf-8")

    counts = collections.Counter(c["kind"] for _b, _p, c in rows)
    report = dict(scene=args.scene.name, renderers=len(sd.renderers), blocks=len(rows),
                  kinds=dict(counts), family_regex=args.family_regex,
                  families_matched=[r["family"] for r in scored if r["matched"]],
                  families_top=scored[:8])
    print(f"{args.scene.name}: blocks={len(rows)} kinds={dict(counts)}")
    print("  命中家族:", report["families_matched"])
    for r in scored[:6]:
        print(f"   score={r['score']:.2f} n={r['count']:<4} single={r['single_cell']:<4} "
              f"aligned={r['aligned']:<4} {r['family']} {'<== 命中' if r['matched'] else ''}")
    if args.report_only:
        (out / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=1), encoding="utf-8")
        return

    # 按命中家族的顶面平面补捞（默认只报告，加 --auto-extend 才参与导出）
    hit_planes, hit_bases = collections.Counter(), collections.Counter()
    for b, _p, c in rows:
        if families.match(families.family_key(b["name"]), args.family_regex) and c["kind"] in ("ground", "high"):
            hit_planes[round(c["max_y"], 2)] += 1
            hit_bases[round(c["min_y"], 2)] += 1
    known = [p for p, _n in hit_planes.most_common(2)]
    known_bases = [p for p, _n in hit_bases.most_common(2)]
    suggested = [x for x in families.suggest(fams, known, known_bases)
                 if not families.match(x["family"], args.family_regex)]
    report["deck_planes"] = known
    report["suggested_families"] = suggested
    if suggested:
        print("  顶面补捞候选:", [(s["family"], s["blocks"]) for s in suggested])
    if args.auto_extend and suggested:
        extra = "|".join(re.escape(s["family"]) for s in suggested)
        args.family_regex = f"{args.family_regex}|{extra}"
        report["family_regex_extended"] = args.family_regex

    # ground/high 分界：默认按命中家族的厚度两簇自动定（不同主题厚度差很大），也可用 --high-threshold 指定
    threshold = None
    if str(args.high_threshold).lower() == "auto":
        thickness = [c["size"][1] for b, _p, c in rows
                     if families.match(families.family_key(b["name"]), args.family_regex)
                     and tiles.TILE_MIN_XZ <= c["size"][0] <= tiles.TILE_MAX_XZ
                     and tiles.TILE_MIN_XZ <= c["size"][2] <= tiles.TILE_MAX_XZ]
        threshold = tiles.auto_high_threshold(thickness)
    else:
        try:
            threshold = float(args.high_threshold)
        except ValueError:
            threshold = tiles.HIGH_MIN_Y
    if abs(threshold - tiles.HIGH_MIN_Y) > 1e-6:
        rows = [(b, part, tiles.classify(part, high_min_y=threshold)) for b, part, cls in rows]
    report["highThreshold"] = threshold
    print(f"  ground/high 厚度分界: {threshold}")

    scene_stem = args.scene.stem
    hit = [r for r in rows if families.match(families.family_key(r[0]["name"]), args.family_regex)]
    aliases, art, defaults = export_art(hit, lib, out, scene_stem)
    model_list, instances = build_models(hit, aliases, art)

    # 多个材质 CAB 时按实际使用次数选主题，同票时按主题名排序。
    known_themes = {t for paths in lib.index.values() for p in paths
                    if (t := naming.Namer.theme_of_path(p))}
    votes = collections.Counter()
    raw_names = {a["name"]: a["sourceName"] for a in art}
    for block, part, cls in hit:
        if cls["kind"] == "multi":
            continue
        for ref in slot_refs(block, part):
            themes = {namer_theme for path in lib.index.get(ref[0], [])
                      if (namer_theme := naming.Namer.theme_of_path(path))}
            if not themes:
                # 场景自带材质（同包 <CAB>.sharedAssets，如 MT_Qcity2 / MT_SecretRoom）没有 arts/maps 路径，
                # 按材质名去对已知主题名兜底；对不上就留空（主题变 unknown，但仍能正常导出）。
                guess = naming.Namer.theme_from_material_name(raw_names[aliases[ref]], known_themes)
                if guess:
                    themes = {guess}
            for candidate in themes:
                votes[candidate] += 1
    theme = min(votes, key=lambda t: (-votes[t], t)) if votes else None
    namer = naming.Namer()
    pack_id = assign_scene(model_list, instances, scene_stem, theme, namer, defaults)
    mdir = out / "models"
    mdir.mkdir(exist_ok=True)
    for stale in mdir.glob("*.json"):
        stale.unlink()
    for m in model_list:
        (mdir / f"{m['id']}.json").write_text(json.dumps(m, ensure_ascii=False), encoding="utf-8")
    report.update(tile_blocks=len(instances), models=len(model_list),
                  identityVersion=skin_registry.VERSION,
                  pipelineVersion=skin_registry.PIPELINE,
                  scenePath=str(args.scene.resolve()), sceneSize=args.scene.stat().st_size,
                  sceneMtime=args.scene.stat().st_mtime_ns, abRoot=str(args.ab_root.resolve()),
                  thresholdRequest=args.high_threshold, autoExtend=args.auto_extend,
                  kinds_hit=dict(collections.Counter(m["kind"] for m in model_list)),
                  materials=[a["name"] for a in art],
                  instances=instances,
                  naming=dict(packId=pack_id, scene=scene_stem, theme=theme,
                              themeCn=namer.theme_names(theme)[1],
                              group=namer.group_of(scene_stem),
                              names=[dict(id=m["id"], hash=m["hash"], name=m["name"], displayName=m["displayName"])
                                     for m in model_list]))
    (out / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"  -> {len(instances)} 块 -> {len(model_list)} 个模型 {report['kinds_hit']}, 材质 {report['materials']}")
    group = report["naming"]["group"]
    first = report["naming"]["names"][0] if report["naming"]["names"] else {}
    print(f"  命名: packId={pack_id} | 前缀={group['groupName'] if group else '?'}"
          f" | 例: {first.get('displayName')} / {first.get('name')}")
    if args.preview:
        import preview
        preview.sheet(out)
    # 生成 Unity 侧要读的 bake.json（AbTileBaker 只认这一份）
    if len(model_list) > skin_registry.LIMIT and args.theme_input:
        return
    emit_bake.emit(out)


if __name__ == "__main__":
    main()
