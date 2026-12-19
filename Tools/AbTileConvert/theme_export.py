"""按「章节/活动」整套导出：扫该章节全部关卡 → 按主题去重 → 每个主题打成一个（或几个）皮肤包。

与逐关导出的区别（见 Docs/34 §12 的实测）：
  · 同章节只有 1~4 种地图风格，逐关导出约 2/3 是重复的；
  · 这里按 `(groupId, 主题)` 汇总所有关卡的模型，按几何指纹 `hash` 并集去重，
    再从持久化索引找回或追加 `ground_001…` / `displayName=<章节>·<主题>·<分类><NNN>`。

产物：
    Library/SkinAudit/abtile-themes/<packId>/      中间产物（与 convert.py 同结构）
    Release/CustomTiles/<平台>/<活动名>-<主题名>[-NNN]-<win|android>.zip
其中 packId = theme_<groupId>_<theme>_<固定分片>，每片最多 128 款。

用法（也可以从 pack_studio.py 选「章节/活动」触发）：
    python -B -X utf8 Tools/AbTileConvert/theme_export.py --group act17side --preview
    python -B -X utf8 Tools/AbTileConvert/theme_export.py --group rogue_6 --no-bake
"""
from __future__ import annotations

import argparse
import collections
import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import bake
import families
import skin_registry
import material_variants
import tiles

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
PY = sys.executable
AB_ROOT = Path("D:/Program Files/Hypergryph Launcher/games/Arknights/"
               "Arknights_Data/StreamingAssets/AB/Windows")
SCENE_OUT = REPO / "Library/SkinAudit/abtile"
THEME_OUT = REPO / "Library/SkinAudit/abtile-themes"
KIND_CN = {"ground": "低地", "high": "高台", "decor": "装饰", "multi": "组合"}


# ---------------------------------------------------------------- 基础

def stage_table():
    return json.loads((HERE / "stage_names.json").read_text(encoding="utf-8"))


def scenes_of_group(group_id, ab_root=AB_ROOT, from_cache=False):
    """该章节/活动下本地存在的关卡（按名字排序）。"""
    stages = stage_table()
    out = []
    for scene, info in stages.items():
        if info.get("groupId") != group_id:
            continue
        if from_cache:
            if (SCENE_OUT / scene / "report.json").is_file():
                out.append((scene, None))
            continue
        ab = next(iter((Path(ab_root) / "scenes").rglob(scene + ".ab")), None)
        if ab is not None:
            out.append((scene, ab))
    return sorted(out)


def group_info(group_id):
    for info in stage_table().values():
        if info.get("groupId") == group_id:
            return dict(groupId=group_id, name=info["groupName"],
                        short=info.get("groupShort") or info["groupName"],
                        slug=info.get("groupSlug") or group_id)
    return None


def read_art(out):
    result = {}
    for entry in json.loads((out / "art.json").read_text(encoding="utf-8")):
        name = entry["name"]
        if name in result or not name or name.startswith("?"):
            raise ValueError(f"{out.name}: 重复或未解析的材质 {name}")
        files = {}
        for slot, tex in entry.get("textures", {}).items():
            leaf = tex["file"]
            path = out / "textures" / leaf
            if Path(leaf).name != leaf or not path.is_file() or not path.stat().st_size:
                raise ValueError(f"{out.name}: 贴图文件无效 {leaf}")
            files[slot] = path
        result[name] = entry, files
    return result


def materials_complete(out):
    """转换缓存自检：每个模型槽位引用的材质都要能在 art.json 里找到。

    旧版转换在"场景自带材质"（同包 `<CAB>.sharedAssets`，如 MT_Qcity2 / MT_SecretRoom）上解析失败时，
    会把材质名退化成 `?<pathID>` 并照样写出 report.json / models / art.json（只在 emit_bake 那一步才报错），
    于是缓存元数据看起来是"完整"的。这里直接按内容校验，避免复用这种坏缓存。
    """
    try:
        art = read_art(out)
        for f in sorted((out / "models").glob("*.json")):
            m = json.loads(f.read_text(encoding="utf-8"))
            for s in m.get("slots", []):
                if s.get("material") not in art:
                    return False
    except Exception:                                          # noqa: BLE001
        return False
    return True


def ensure_converted(scene, ab, log=None, ab_root=AB_ROOT, high_threshold=None):
    """只有显式离线合并才复用未经源文件校对的转换结果。"""
    out = SCENE_OUT / scene
    if ab is None:
        return out
    threshold = str(high_threshold or "auto")
    report = out / "report.json"
    if report.exists() and (out / "art.json").exists():
        try:
            meta = json.loads(report.read_text(encoding="utf-8"))
        except ValueError:
            meta = {}
        stat = ab.stat()
        if (isinstance(meta, dict) and meta.get("identityVersion") == skin_registry.VERSION
                and meta.get("pipelineVersion") == skin_registry.PIPELINE
                and meta.get("scenePath") == str(ab.resolve())
                and meta.get("sceneSize") == stat.st_size and meta.get("sceneMtime") == stat.st_mtime_ns
                and meta.get("abRoot") == str(Path(ab_root).resolve())
                and meta.get("thresholdRequest") == threshold and not meta.get("autoExtend")
                and meta.get("family_regex") == families.DEFAULT_TOKEN
                and meta.get("models") == len(list((out / "models").glob("*.json")))
                and (meta["models"] > skin_registry.LIMIT or (out / "bake.json").is_file())
                and materials_complete(out)):
            return out
        if log:
            log(f"    {scene}: 缓存失效（材质未解析/内容不完整），重新转换")
    cmd = [PY, "-B", "-X", "utf8", str(HERE / "convert.py"), "--scene", str(ab), "--out", str(out),
           "--ab-root", str(ab_root), "--high-threshold", threshold, "--theme-input"]
    r = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                       encoding="utf-8", errors="replace")
    if r.returncode:
        raise RuntimeError(f"{scene}: 转换失败\n{r.stdout[-1400:]}")
    return out


# ---------------------------------------------------------------- 合并 / 打包

def collect_theme_models(group_id, scenes, log=None, ab_root=AB_ROOT, high_threshold=None):
    """→ {theme: {"themeCn":…, "models": {hash: model}, "art": {name: entry}, "textures": {文件: 路径}}}}"""
    themes = {}
    for scene, ab in sorted(scenes):
        out = ensure_converted(scene, ab, log, ab_root, high_threshold)
        report = json.loads((out / "report.json").read_text(encoding="utf-8"))
        naming = report.get("naming") or {}
        if (naming.get("scene") != scene or (naming.get("group") or {}).get("groupId") != group_id
                or report.get("models") != len(list((out / "models").glob("*.json")))):
            raise ValueError(f"{scene}: 转换结果不完整或活动不符，请重新转换")
        theme = naming.get("theme") or "unknown"
        theme_cn = naming.get("themeCn")
        bucket = themes.setdefault(theme, dict(themeCn=None, models={}, sources={}, pending=[], scenes=[]))
        bucket["scenes"].append(scene)
        if bucket["themeCn"] is None and theme_cn:
            bucket["themeCn"] = theme_cn
        art = read_art(out)
        for f in sorted((out / "models").glob("*.json")):
            m = json.loads(f.read_text(encoding="utf-8"))
            h = m.get("hash", "")
            if not skin_registry.FINGERPRINT.fullmatch(h) or h.split("_")[0] != m["kind"]:
                raise ValueError(f"{f}: 缺少有效的模型指纹，请重新转换")
            for slot in m["slots"]:
                name = slot["material"]
                if name not in art:
                    raise ValueError(f"{scene}: 缺材质 {name}")
                bucket["sources"][scene, name] = art[name]
            bucket["pending"].append((scene, m))
        if log:
            log(f"    {scene}: 主题 {theme}，{report['models']} 个模型")

    # 同名材质可能来自不同场景，不能在分配变体之前根据旧 hash 去重。
    for theme, bucket in themes.items():
        aliases, art, textures, defaults = material_variants.resolve(
            ("theme", group_id, theme), bucket.pop("sources"))
        bucket.update(art=art, textures=textures, defaults=defaults)
        for (scene, source), name in aliases.items():
            if log and source != name:
                log(f"    {scene}: 材质 {source} → {name}")
        for scene, model in bucket.pop("pending"):
            slots = [dict(s, material=aliases[scene, s["material"]]) for s in model["slots"]]
            # 从原始槽位指纹重新绑定，避免同一变体在单关和主题中得到不同名字时重复散列。
            original = model.get("sourceHash", model["hash"])
            if not skin_registry.FINGERPRINT.fullmatch(original) or original.split("_")[0] != model["kind"]:
                raise ValueError(f"{scene}: 原始模型指纹无效")
            changed = any(s["material"] != art[s["material"]]["sourceName"] for s in slots)
            model["hash"] = tiles.rebind_id(original, slots) if changed else original
            model["slots"] = slots
            bucket["models"].setdefault(model["hash"], model)
    return themes


def write_pack(group, theme, bucket, out_root):
    """按历史分片写出本次出现的模型。编号和分片只追加，不随集合重排。"""
    scope = ("theme", group["groupId"], theme)
    assignments = skin_registry.allocate(scope, bucket["models"], defaults=bucket["defaults"])
    chunks = collections.defaultdict(list)
    for h in sorted(bucket["models"]):
        mid, part = assignments[h]
        chunks[part].append((mid, bucket["models"][h]))
    theme_slug = theme.lower()
    theme_cn = bucket["themeCn"] or theme_slug
    written = []
    for part, chunk in sorted(chunks.items()):
        pid = skin_registry.part_id(scope, part)
        out = out_root / pid
        (out / "models").mkdir(parents=True, exist_ok=True)
        (out / "textures").mkdir(exist_ok=True)
        (out / "bake.json").unlink(missing_ok=True)
        for stale in (out / "models").glob("*.json"):
            stale.unlink()
        group_pascal = "".join(p[:1].upper() + p[1:] for p in group["slug"].split("_") if p)
        theme_pascal = "".join(p[:1].upper() + p[1:] for p in theme_slug.split("_") if p)
        names = []
        for mid, m in sorted(chunk):
            kind, nnn = mid.rsplit("_", 1)
            kind_key = kind.capitalize()
            display = [group["short"], theme_cn, KIND_CN.get(kind, kind_key) + nnn]
            item = dict(m, id=mid, name=f"Tile_{group_pascal}{theme_pascal}_{kind_key}_{nnn}",
                        displayName="·".join(display))
            (out / "models" / f"{mid}.json").write_text(json.dumps(item, ensure_ascii=False), encoding="utf-8")
            names.append(dict(id=mid, hash=m["hash"], name=item["name"], displayName=item["displayName"]))

        # 材质 + 贴图（只带这个块用到的）
        used = {s["material"] for _, m in chunk for s in m.get("slots", [])}
        art = [a for n, a in bucket["art"].items() if n in used]
        for a in art:
            for t in (a.get("textures") or {}).values():
                src = bucket["textures"][t["file"]]
                shutil.copyfile(src, out / "textures" / t["file"])
        (out / "art.json").write_text(json.dumps(art, ensure_ascii=False, indent=1), encoding="utf-8")

        report = dict(group=group["groupId"], theme=theme, themeCn=theme_cn, scenes=len(bucket["scenes"]), models=len(chunk),
                      identityVersion=skin_registry.VERSION, pipelineVersion=skin_registry.PIPELINE,
                      sourceScenes=bucket["scenes"],
                      kinds=dict(collections.Counter(m["kind"] for _, m in chunk)),
                      materials=[a["name"] for a in art], chunk=part, chunks=len(chunks),
                      naming=dict(packId=pid, scene=f"{group['slug']}_{theme_slug}", theme=theme,
                                  themeCn=theme_cn, group=group, names=names))
        (out / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=1), encoding="utf-8")
        import emit_bake
        emit_bake.emit(out)
        written.append((pid, out, len(chunk)))
    return written


def publish_packset(scope, packages):
    """供安装器核对整套发布物。只列出注册表中确有历史记录的空分片。"""
    base = skin_registry.scope_key(scope)
    paths = dict(packages)
    if not paths or len(paths) != len(packages) or len({p.parent for p in paths.values()}) != 1:
        raise ValueError(f"{base} 的发布分片重复、为空或分散在不同目录")
    history = collections.defaultdict(list)
    records = skin_registry._read(skin_registry.ROOT / (base + ".json"), scope)
    for record in records.values():
        pid = skin_registry.part_id(scope, record["part"])
        history[pid].append(record["id"])
    if not paths.keys() <= history.keys():
        raise ValueError(f"{base} 的分片与注册表不符")
    packs = {}
    for pid, path in paths.items():
        with path.open("rb") as src:
            h = hashlib.sha256()
            for chunk in iter(lambda: src.read(1024 * 1024), b""):
                h.update(chunk)
            packs[pid] = h.hexdigest()
    retired = {pid: sorted(ids) for pid, ids in history.items() if pid not in paths}
    file = next(iter(paths.values())).parent / (base + ".packset.json")
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=file.parent,
                                     delete=False, suffix=".tmp") as out:
        json.dump(dict(version=1, base=base, packs=packs, retired=retired), out, indent=2)
        out.write("\n")
    Path(out.name).replace(file)
    return file


def export_group(group_id, unity=None, ab_root=AB_ROOT, do_bake=True, install_streaming=False,
                 preview=False, log=print, high_threshold=None, from_cache=False, out_root=None, platform="both"):
    """扫描一个章节/活动 → 按主题去重 → 逐主题产出皮肤包。返回 [(packId, zip 或目录)]。"""
    group = group_info(group_id)
    if group is None:
        log(f"未知章节/活动：{group_id}")
        return []
    scenes = scenes_of_group(group_id, ab_root, from_cache)
    if not scenes:
        log(f"{group_id}: 本地没有可用关卡")
        return []
    log(f"== {group['short']}（{group_id}）：{len(scenes)} 关")
    themes = collect_theme_models(group_id, scenes, log, ab_root, high_threshold)
    results = []
    scopes = {}
    for theme, bucket in sorted(themes.items(), key=lambda kv: -len(kv[1]["models"])):
        theme_cn = bucket["themeCn"]
        packs = write_pack(group, theme, bucket, THEME_OUT)
        log(f"  主题 {theme}（{theme_cn or '—'}）：{len(bucket['models'])} 个模型 → {len(packs)} 包")
        for pid, out, n in packs:
            if preview:
                import preview as pv
                pv.sheet(out)
            results.append((pid, out))
            scopes[pid] = ("theme", group_id, theme)
            log(f"    → {pid}（{n} 款）：{out}")
    if not do_bake or not results:
        return results
    if unity is None:
        raise ValueError("未指定 Unity")
    expected = {name for name, info in stage_table().items() if info.get("groupId") == group_id}
    complete = not from_cache and {name for name, _ in scenes} == expected

    def prepare_sets(pairs):
        grouped = collections.defaultdict(list)
        for pid, path in pairs:
            grouped[scopes[pid]].append((pid, path))
        for scope, release in grouped.items():
            file = publish_packset(scope, release)
            log(f"    {file.parent.name} 分片清单 {file.name}")

    if not complete:
        log("本次为缓存合并或缺少关卡，仅提供 ZIP，不生成用于清理的分片清单")
    releases = bake.build_many(results, unity=unity, platform=platform, out_root=out_root,
                               install=install_streaming, log=log, prepare_sets=prepare_sets if complete else None)
    outputs = [item for pairs in releases.values() for item in pairs]
    for _, path in outputs:
        log(f"OUTPUT={path}")
    return outputs


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--group", action="append", required=True, help="章节/活动 groupId（如 act17side / rogue_6）")
    bake.add_options(ap)
    ap.add_argument("--ab-root", type=Path, default=AB_ROOT)
    ap.add_argument("--from-cache", action="store_true", help="仅合并已转换的本地场景，需确认缓存覆盖完整")
    ap.add_argument("--high-threshold")
    ap.add_argument("--no-bake", action="store_true")
    ap.add_argument("--preview", action="store_true")
    args = ap.parse_args()
    for g in args.group:
        if not export_group(g, unity=args.unity, do_bake=not args.no_bake, ab_root=args.ab_root,
                            from_cache=args.from_cache, high_threshold=args.high_threshold,
                            out_root=args.out, platform=args.platform,
                            install_streaming=args.install_streaming, preview=args.preview):
            return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
