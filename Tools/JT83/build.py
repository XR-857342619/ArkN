"""Build an independent custom/jt83 pack in a disposable Unity project."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile

from extract import CAB, MATERIALS, extract

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUTPUT = ROOT / "Release/CustomTiles"
PLATFORMS = {"Win64": "StandaloneWindows64", "Android": "Android"}


def arguments():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--pipeline", type=Path, default=Path("D:/Ark4AI/Tools/zhou_pipeline"))
    p.add_argument("--scene", type=Path, default=Path(
        "D:/Documents/OpenBachelor/OpenBachelorS-master/asset/26-11-27-15-08-30-14016618/"
        "scenes_obt_main_level_main_08-17_level_main_08-17.dat"))
    p.add_argument("--unity", type=Path, default=Path("D:/Program Files/Unity 2021.3.39f1/Editor/Unity.exe"))
    group = p.add_mutually_exclusive_group(required=True)
    group.add_argument("--resources", type=Path, help="Matching JT8-3 material and texture AB")
    group.add_argument("--art", type=Path, help="Directory with MT_Bridge.png and MT_Bridge_Common.png")
    group.add_argument("--substitute", action="store_true", help="Use original procedural test panels")
    p.add_argument("--target", choices=PLATFORMS, action="append", help="Default: both")
    p.add_argument("--prepare-only", action="store_true")
    return p.parse_args()


def default_art(name):
    return dict(name=name, color=[1]*4, scale=[1, 1], offset=[0, 0], metallic=.1,
                smoothness=.22, cutoff=.5, cutout=name.endswith("_Common"))


def read_art(akio, resources, destination):
    # Reject mismatched dependencies. Path IDs alone are not globally unique.
    env = akio.unitypy().load(resources.read_bytes())
    lookup = {akio.key_of(o): o for o in env.objects}
    art = []
    for path_id, name in MATERIALS.items():
        reader = lookup.get((CAB, path_id))
        if reader is None or reader.type.name != "Material":
            raise ValueError(f"Missing {CAB}/{path_id} in {resources}")
        m = reader.read()
        props = m.m_SavedProperties
        textures = dict(props.m_TexEnvs)
        key = next((key for key in ("_MainTex", "_BaseMap", "_BaseColorMap", "_AlbedoTex")
                    if key in textures and textures[key].m_Texture.m_PathID), None)
        if not key:
            raise ValueError(f"{m.m_Name}: no recognized base texture in {list(textures)}")
        tex = textures[key]
        pointer = tex.m_Texture
        file = CAB
        if pointer.m_FileID:
            file = Path(reader.assets_file.externals[pointer.m_FileID - 1].path).name
        source = lookup.get((file, pointer.m_PathID))
        if source is None or source.type.name != "Texture2D":
            raise ValueError(f"Missing texture {file}/{pointer.m_PathID} for {m.m_Name}")
        source.read().image.save(destination / (name + ".png"))
        entry = default_art(name)
        entry.update(source=m.m_Name, textureProperty=key, texturePathId=str(pointer.m_PathID),
                     scale=[tex.m_Scale.x, tex.m_Scale.y], offset=[tex.m_Offset.x, tex.m_Offset.y])
        colors = dict(props.m_Colors)
        color = colors.get("_Color") or colors.get("_BaseColor")
        if color:
            entry["color"] = [color.r, color.g, color.b, color.a]
        values = dict(props.m_Floats)
        for prop, attr in [("_Metallic", "metallic"), ("_Glossiness", "smoothness"), ("_Cutoff", "cutoff")]:
            if prop in values:
                entry[attr] = values[prop]
        art.append(entry)
    return art


def prepare(args, akio):
    models, index = extract(akio, args.scene)
    mode = "substitute" if args.substitute else "resources" if args.resources else "png"
    ids = [m["id"] for m in models]
    stamp = hashlib.sha256(",".join(ids).encode()).hexdigest()[:10]
    project = ROOT / "Library/SkinAudit" / f"P23JT83-{mode}-{stamp}"
    for folder in ["Assets/Editor", "Assets/jt83", "Assets/JT83Art", "Packages", "ProjectSettings"]:
        (project / folder).mkdir(parents=True, exist_ok=True)
    for script in [ROOT / "Assets/Scripts/MapBuild/CustomTilePack.cs", HERE / "BridgePanels.cs", HERE / "Jt83Baker.cs",
                   HERE / "Jt83Preview.cs"]:
        shutil.copyfile(script, project / "Assets/Editor" / script.name)
    shutil.copyfile(ROOT / "ProjectSettings/ProjectVersion.txt", project / "ProjectSettings/ProjectVersion.txt")
    modules = ["physics", "imageconversion", "jsonserialize", "assetbundle"]
    manifest = {"dependencies": {"com.unity.modules." + mod: "1.0.0" for mod in modules}}
    (project / "Packages/manifest.json").write_text(json.dumps(manifest), encoding="utf8")
    dest = project / "Assets/JT83Art"
    art = [default_art(name) for name in MATERIALS.values()]
    if args.resources:
        art = read_art(akio, args.resources, dest)
    if args.art:
        for name in MATERIALS.values():
            shutil.copyfile(args.art / (name + ".png"), dest / (name + ".png"))
    job = dict(art=art, models=models, substitute=args.substitute)
    (project / "jt83.json").write_text(json.dumps(job, allow_nan=False), encoding="utf8")
    index.update(artMode=mode, art=art, ids=ids)
    (project / "index.json").write_text(json.dumps(index, indent=2), encoding="utf8")
    print(f"{project}: {len(index['instances'])} tiles -> {len(ids)} models, art={mode}", flush=True)
    return project, index


def verify(akio, archive, platform, index):
    with zipfile.ZipFile(archive) as z:
        meta = json.loads(z.read("jt83/pack.json"))
        data = z.read("jt83/tiles_jt83.bundle")
    if (meta["ids"] != index["ids"] or meta["version"] != 1 or meta["platform"] != platform
            or meta["packId"] != "jt83" or hashlib.sha256(data).hexdigest() != meta["sha256"]):
        raise ValueError("Manifest mismatch")
    env = akio.unitypy().load(data)
    objects = list(env.objects)
    names = [name for o in objects if o.type.name == "AssetBundle" for name, _ in o.read().m_Container]
    if sorted(names) != index["ids"]:
        raise ValueError("Bundle keys differ from model IDs")
    for kind, expected in [("Mesh", index["ids"]), ("Material", MATERIALS.values()), ("Texture2D", MATERIALS.values())]:
        if sorted(o.read().m_Name for o in objects if o.type.name == kind) != sorted(expected):
            raise ValueError(f"{kind} content mismatch or duplication")


def build(args, project, target, index, akio):
    log = project / (target + ".log")
    receipt = project / "output.txt"
    receipt.write_text("", encoding="utf8")
    command = [str(args.unity), "-batchmode", "-nographics", "-quit", "-projectPath", str(project),
               "-buildTarget", target, "-executeMethod", "Jt83Baker.Build", "-logFile", str(log)]
    print("Building", target, log, flush=True)
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = subprocess.SW_HIDE
    result = subprocess.run(command, startupinfo=startup)
    if result.returncode or not receipt.stat().st_size:
        raise RuntimeError(f"Unity build failed; see {log}")
    archive = Path(receipt.read_text(encoding="utf-8-sig"))
    platform = PLATFORMS[target]
    verify(akio, archive, platform, index)
    output = OUTPUT / platform / archive.name.replace("jt83-", "jt83-" + index["artMode"] + "-")
    output.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(archive, output)
    print("Verified", output, output.stat().st_size, flush=True)


def main():
    args = arguments()
    sys.path.insert(0, str(args.pipeline.resolve()))
    import akio
    project, index = prepare(args, akio)
    if args.prepare_only:
        return
    for target in args.target or PLATFORMS:
        build(args, project, target, index, akio)
    preview = OUTPUT / ("jt83-uv-" + index["artMode"] + ".png")
    shutil.copyfile(project / "preview.png", preview)
    attachment = OUTPUT / ("jt83-materials-" + index["artMode"] + ".zip")
    with zipfile.ZipFile(attachment, "w", zipfile.ZIP_DEFLATED) as z:
        for file in ["index.json", "preview.png", "Assets/JT83Art.meta"]:
            z.write(project / file, file)
        for name in MATERIALS.values():
            for suffix in [".mat", ".mat.meta", ".png", ".png.meta"]:
                file = "Assets/JT83Art/" + name + suffix
                z.write(project / file, file)
    print("Art and index:", attachment)


if __name__ == "__main__":
    main()
