"""把 AbTileConvert 的输出目录压成一份 Unity 侧 `bake.json`（JsonUtility 可读）。

为什么不让 Unity 读我们的原始 JSON：`art.json` 里 `floats/colors/textures` 都是字典，
Unity 的 `JsonUtility` 不支持字典；这里摊平成具名字段 + 扁平数组，Unity 侧零依赖。
"""
from __future__ import annotations

import argparse
import glob
import json
import re
from pathlib import Path

FLOAT_FIELDS = {"metallic": "_Metallic", "smoothness": "_Glossiness", "cutoff": "_Cutoff",
                "mode": "_Mode", "bumpScale": "_BumpScale", "occlusionStrength": "_OcclusionStrength"}
TEX_SLOT = {"_MainTex": "mainTex", "_BumpMap": "bumpTex", "_MetallicGlossMap": "metalTex",
            "_EmissionMap": "emissionTex", "_OcclusionMap": "occlusionTex"}


def flat(rows):
    return [round(float(v), 6) for row in rows for v in row]


def safe_pack_id(name):
    value = re.sub(r"[^a-z0-9_-]+", "_", name.lower()).strip("_")
    if not value or not re.match(r"^[a-z0-9]", value):
        value = "p" + value
    return value[:48]


def emit(level_dir, pack_id=None, limit=128):
    level_dir = Path(level_dir)
    naming = {}
    report_file = level_dir / "report.json"
    report = {}
    if report_file.exists():
        report = json.loads(report_file.read_text(encoding="utf-8"))
        naming = report.get("naming") or {}
    declared = naming.get("packId")
    if declared and pack_id and declared != pack_id:
        raise ValueError(f"包 ID 与索引不一致: {declared} != {pack_id}")
    pack_id = declared or pack_id or safe_pack_id(level_dir.name)
    art_list = json.loads((level_dir / "art.json").read_text(encoding="utf-8"))

    art = []
    for a in art_list:
        floats, colors, keywords = a.get("floats", {}), a.get("colors", {}), set(a.get("keywords") or [])
        tex = a.get("textures", {})
        entry = dict(name=a["name"],
                     color=colors.get("_Color", [1, 1, 1, 1]),
                     emissionColor=colors.get("_EmissionColor", [0, 0, 0, 1]),
                     cutout=("_ALPHATEST_ON" in keywords) or floats.get("_Mode") == 1,
                     emission="_EMISSION" in keywords,
                     normalmap="_NORMALMAP" in keywords and "_BumpMap" in tex,
                     metallicgloss="_METALLICGLOSSMAP" in keywords and "_MetallicGlossMap" in tex)
        for key, src in FLOAT_FIELDS.items():
            entry[key] = float(floats.get(src, 1.0 if key == "bumpScale" else 0.0))
        for slot, key in TEX_SLOT.items():
            entry[key] = tex[slot]["file"] if slot in tex else ""
        if "_MainTex" in tex:
            entry["mainTexScale"] = tex["_MainTex"].get("scale", [1, 1])
            entry["mainTexOffset"] = tex["_MainTex"].get("offset", [0, 0])
        else:
            entry["mainTexScale"], entry["mainTexOffset"] = [1, 1], [0, 0]
        art.append(entry)

    known = {a["name"] for a in art}
    if len(known) != len(art):
        raise ValueError(f"{level_dir}: art.json 存在重复材质名，需重新转换")
    models = []
    for f in sorted(glob.glob(str(level_dir / "models/*.json"))):
        m = json.loads(Path(f).read_text(encoding="utf-8"))
        slots = []
        for s in m["slots"]:
            if s["material"] not in known:
                raise ValueError(f"{m['id']}: 材质 {s['material']} 不在 art.json 里")
            slots.append(dict(material=s["material"], triangles=[int(i) for i in s["indices"]]))
        models.append(dict(id=m["id"], kind=m["kind"], name=m.get("name", ""),
                           displayName=m.get("displayName", ""),
                           positions=flat(m["positions"]), normals=flat(m["normals"]),
                           uv=flat(m["uv"]), slots=slots))
    if len(models) > limit:
        raise ValueError(f"单包最多 {limit} 款皮肤，当前 {len(models)}")

    # zip 命名用：活动名/章节名 + 主题名 + 分包序号（单包时 part=parts=1，名字里不写序号）。
    group = naming.get("group") or {}
    group_name = group.get("short") or group.get("groupShort") or group.get("groupName") or ""
    theme_name = naming.get("themeCn") or naming.get("theme") or ""
    part = int(report.get("chunk") or 1)
    parts = int(report.get("chunks") or 1)
    job = dict(packId=pack_id, groupName=group_name, theme=theme_name, part=part, parts=parts,
               art=art, models=models)
    out = level_dir / "bake.json"
    out.write_text(json.dumps(job, ensure_ascii=False), encoding="utf-8")
    print(f"{level_dir.name}: bake.json -> {len(art)} 材质, {len(models)} 模型, packId={pack_id}")
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("dirs", nargs="+", type=Path)
    ap.add_argument("--pack-id")
    args = ap.parse_args()
    for d in args.dirs:
        emit(d, args.pack_id)


if __name__ == "__main__":
    main()
