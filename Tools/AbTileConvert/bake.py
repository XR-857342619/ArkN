"""把已转换的一个或多个目录烘焙成 Windows / Android 皮肤包。

python Tools/AbTileConvert/bake.py <dir> [<dir> ...] --platform both
每个目标只启动一次隔离 Unity。双端共用同一份模型、贴图和 ID，全部校验通过才发布。
"""
from __future__ import annotations

import argparse
import collections
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

import install_pack as installer
import skin_registry

REPO = Path(__file__).resolve().parents[2]
UNITY = Path("D:/Program Files/Unity 2021.3.39f1/Editor/Unity.exe")
WINDOWS = "StandaloneWindows64"
ANDROID = "Android"
TARGETS = {"windows": (WINDOWS,), "android": (ANDROID,), "both": (WINDOWS, ANDROID)}
BUILD_TARGET = {WINDOWS: "Win64", ANDROID: "Android"}
DEFAULT_OUT = REPO / "Release/CustomTiles"
# zip 末尾的平台标识（两端 zip 可能被放进同一个目录，必须能区分）
PLATFORM_TAG = {WINDOWS: "win", ANDROID: "android"}
NAME_BAD = re.compile(r'[\\/:*?"<>|\x00-\x1f]')


def clean_name(text):
    """文件名安全：去掉 Windows 非法字符与首尾空白/点。章节名里的 `·` 合法，保留。"""
    text = NAME_BAD.sub("_", str(text or ""))
    return re.sub(r"\s+", " ", text).strip().strip(". ")


def zip_stem(job, platform):
    """zip 主名：`<活动名/章节名>-<主题名>[-NNN]-<平台>`。

    主题名直接用英文主题键（`arts/maps/map_<theme>` 那一段，如 kjerag / goldboat / chernobog_a），
    不维护中文映射表；Activity 名取 `naming.group.short`（如 愚人号 / 风雪过境 / 黑暗时代·上）。
    缺活动名或主题名（装置包等）时退回 `<packId>-<平台>`。
    分包：只有 `parts > 1`（超过 128 上限被拆包）才追加 `-001` / `-002` 这样的序号。
    """
    tag = PLATFORM_TAG.get(platform, "")
    group = clean_name(job.get("groupName"))
    theme = clean_name(job.get("theme"))
    if group and theme:
        stem = f"{group}-{theme}"
        if int(job.get("parts") or 1) > 1:
            stem += f"-{int(job.get('part') or 1):03d}"
    else:
        stem = job["packId"]
    return f"{stem}-{tag}" if tag else stem


def add_options(ap):
    ap.add_argument("--platform", choices=TARGETS, default="both", help="输出平台，默认 both")
    ap.add_argument("--out", type=Path, default=DEFAULT_OUT, help="发布根目录，下面按平台分目录")
    ap.add_argument("--unity", type=Path, default=UNITY)
    ap.add_argument("--install-streaming", action="store_true", help="校验后备份并安装到主工程对应平台目录")


def output_root(path):
    root = Path(path or DEFAULT_OUT).absolute()
    # 旧版 --out 可能已经指向平台目录。
    return root.parent if root.name in BUILD_TARGET else root


def stage(project):
    for sub in ["Assets/Editor", "Packages", "ProjectSettings"]:
        (project / sub).mkdir(parents=True, exist_ok=True)
    for script in [REPO / "Assets/Scripts/MapBuild/CustomTilePack.cs",
                   REPO / "Assets/Scripts/MapBuild/Editor/AbTileBaker.cs"]:
        shutil.copyfile(script, project / "Assets/Editor" / script.name)
    shutil.copyfile(REPO / "ProjectSettings/ProjectVersion.txt", project / "ProjectSettings/ProjectVersion.txt")
    modules = ["physics", "imageconversion", "jsonserialize", "assetbundle"]
    (project / "Packages/manifest.json").write_text(
        json.dumps({"dependencies": {"com.unity.modules." + m: "1.0.0" for m in modules}}), encoding="utf8")


def snapshot(inputs, folder):
    """只复制本次 bake.json 引用的 PNG，隔离重转、旧缓存残留和平台导入设置。"""
    jobs = {}
    for pid, src in inputs:
        installer.validate_id(pid)
        if pid in jobs:
            raise ValueError(f"批次内重复包 ID：{pid}")
        raw = (src / "bake.json").read_bytes()
        job = json.loads(raw.decode("utf-8-sig"))
        if job.get("packId") != pid:
            raise ValueError(f"包 ID 与 bake.json 不一致：{pid}")
        ids = [m["id"] for m in job["models"]]
        if (not 1 <= len(ids) <= skin_registry.LIMIT or len(set(ids)) != len(ids)
                or any(not skin_registry.ID.fullmatch(i) for i in ids)):
            raise ValueError(f"{pid} 模型 ID 重复、为空、超限或无效")
        dest = folder / pid
        (dest / "textures").mkdir(parents=True)
        (dest / "bake.json").write_bytes(raw)
        for tex in {a.get(k) for a in job["art"] for k in
                    ("mainTex", "bumpTex", "metalTex", "emissionTex", "occlusionTex")} - {None, ""}:
            if Path(tex).name != tex or not tex.lower().endswith(".png"):
                raise ValueError(f"非法贴图路径：{tex}")
            shutil.copyfile(src / "textures" / tex, dest / "textures" / tex)
        jobs[pid] = job
    if not jobs:
        raise ValueError("没有可打包的模型")
    return jobs


def run_unity(project, unity, source_dir, jobs, platform):
    log = project / "bake.log"
    batch = project / "jobs.json"
    batch.write_text(json.dumps(dict(platform=platform, ids=list(jobs), root=str(source_dir))), encoding="utf-8")
    cmd = [str(unity), "-batchmode", "-nographics", "-quit", "-projectPath", str(project),
           "-buildTarget", BUILD_TARGET[platform], "-executeMethod", "AbTileBaker.BuildBatch",
           "-abTileBatch", str(batch), "-logFile", str(log)]
    startup = None
    if sys.platform == "win32":
        startup = subprocess.STARTUPINFO()
        startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        startup.wShowWindow = subprocess.SW_HIDE
    result = subprocess.run(cmd, startupinfo=startup)
    receipt = project / "output.txt"
    paths = receipt.read_text(encoding="utf-8-sig").splitlines() if receipt.exists() else []
    if result.returncode or len(paths) != len(jobs):
        lines = log.read_text(encoding="utf-8", errors="replace").splitlines() if log.exists() else []
        relevant = [s for s in lines if "Exception" in s or "error" in s.lower()]
        raise RuntimeError(f"{platform} Unity 构建失败（exit={result.returncode}）\n"
                           + "\n".join((relevant or lines)[-12:]))
    return [Path(p) for p in paths]


def verify(path, job, platform):
    """检查真正要发布的 ZIP，不能只验证 Unity 生成目录或清单自述。"""
    import abio
    pid, meta, size = installer.check_zip(path, platform=platform)
    models = sorted(job["models"], key=lambda m: m["id"])
    ids = [m["id"] for m in models]
    names = [m.get("displayName") or "" for m in models]
    if pid != job["packId"] or meta["ids"] != ids or meta.get("displayNames") != names:
        raise ValueError(f"{platform}/{pid} 包 ID、模型 ID 或显示名与共享输入不一致")
    with zipfile.ZipFile(path) as z:
        env = abio.unitypy().load(z.read(f"{pid}/tiles_{pid}.bundle"))
    types = collections.Counter()
    keys = []
    for o in env.objects:
        if o.assets_file.target_platform.name != platform or str(o.assets_file.unity_version) != meta["unity"]:
            raise ValueError(f"{pid} 实际 bundle 平台或 Unity 版本不符")
        types[o.type.name] += 1
        if o.type.name == "AssetBundle":
            keys.extend(name for name, _ in o.read().m_Container)
    if (sorted(keys) != ids or types["Mesh"] != len(ids) or not types["Material"]
            or not types["Texture2D"] and any(a.get("mainTex") for a in job["art"])):
        raise ValueError(f"{platform}/{pid} 资源键、网格或材质不完整：{types}")
    return meta, size


def identity(meta):
    return tuple(meta.get(k) for k in ("version", "unity", "packId", "ids", "displayNames"))


def install_to_project(path):
    install_many({WINDOWS: [(installer.check_zip(path)[0], path)]})


def install_many(releases):
    root = installer.installation_root(installer.project_target(REPO))
    plans = {}
    for platform, pairs in releases.items():
        dest = installer.platform_root(root, platform)
        changes, originals = {}, {}
        for pid, path in pairs:
            actual, expected, size = installer.check_zip(path, platform=platform)
            if actual != pid:
                raise ValueError(f"包 ID 不一致：{pid} / {actual}")
            current = installer.read_pack(dest, pid, platform=platform)
            if current != expected:
                changes[pid] = path, expected, size
                if current:
                    originals[pid] = current
        plans[platform] = changes, originals
    for platform, (changes, _) in plans.items():
        other = ANDROID if platform == WINDOWS else WINDOWS
        for pid, (_, expected, _) in changes.items():
            counterpart = plans.get(other, ({}, {}))[0].get(pid)
            existing = counterpart[1] if counterpart else installer.read_pack(
                installer.platform_root(root, other), pid, platform=other)
            if existing and identity(existing) != identity(expected):
                raise ValueError(f"{pid} 与另一端不匹配，请同时安装双端版本")
    installer.commit_platforms(root, plans)


def pack_id_of(path, cache=None):
    """读 zip 里 pack.json 的 packId（zip 名字不再带 packId，只能按内容认）。"""
    if cache is not None and path in cache:
        return cache[path]
    pid = None
    try:
        with zipfile.ZipFile(path) as archive:
            name = next((n for n in archive.namelist() if n.endswith("/pack.json")), None)
            if name:
                pid = json.loads(archive.read(name).decode("utf-8-sig")).get("packId")
    except Exception:                                          # noqa: BLE001
        pid = None
    if cache is not None:
        cache[path] = pid
    return pid


def stale_versions(dest, pid, cache=None):
    """同一 packId 的旧 zip（Release/<平台>/ 里只留最新一个；bake 不是字节确定性的，
    每次烘出来的 bundle SHA 都不同，不清理会越堆越多）。"""
    if not pid or dest.suffix != ".zip":
        return []
    return [path for path in sorted(dest.parent.glob("*.zip"))
            if path != dest and installer.inspect_path(path, directory=False)
            and pack_id_of(path, cache) == pid]


def publish(stage_root, destination, releases, install):
    """所有 ZIP 和主题清单先在目标卷备妥，再替换；中途失败时还原上次发布。
    同一 packId 的旧版本 zip 会被移到暂存区的 previous/ 下（失败可还原），不再留在发布目录里。"""
    pid_by_name = {Path(path).name: pid for pairs in releases.values() for pid, path in pairs}
    pid_cache = {}
    moved = []
    removed = []
    try:
        for path in sorted(stage_root.glob("*/*")):
            rel = path.relative_to(stage_root)
            dest = destination / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            old = stage_root.parent / "previous" / rel
            if installer.inspect_path(dest, directory=False):
                old.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(dest, old)
            os.replace(path, dest)
            moved.append((dest, old))
            for stale in stale_versions(dest, pid_by_name.get(dest.name), pid_cache):
                keep = stage_root.parent / "previous" / stale.relative_to(destination)
                keep.parent.mkdir(parents=True, exist_ok=True)
                os.replace(stale, keep)
                removed.append((keep, stale))
        if install:
            install_many(releases)
    except (Exception, KeyboardInterrupt):
        for keep, dest in reversed(removed):
            if keep.exists():
                os.replace(keep, dest)
        for dest, old in reversed(moved):
            if old.exists():
                os.replace(old, dest)
            else:
                dest.unlink()
        raise


def build_many(inputs, *, unity=UNITY, platform="both", out_root=None, install=False,
               prepare_sets=None, log=print, no_run=False):
    targets = TARGETS[platform]
    base = REPO / "Library/SkinAudit"
    base.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="TileBatch-", dir=base))
    try:
        jobs = snapshot(inputs, work / "inputs")
        paths, verified = {}, {}
        for target in targets:
            project = work / target
            stage(project)
            if no_run:
                log(f"隔离工程：{project}")
                continue
            log(f"[{target}] 启动 Unity，打包 {len(jobs)} 个分片")
            outputs = run_unity(project, unity, work / "inputs", jobs, target)
            paths[target] = []
            if len(outputs) != len(jobs):
                raise ValueError(f"{target} 分片不完整")
            for (pid, job), path in zip(jobs.items(), outputs):
                meta, size = verify(path, job, target)
                if identity(meta) != verified.setdefault(pid, identity(meta)):
                    raise ValueError(f"{pid} 双端存档键不一致")
                paths[target].append((pid, path))
                log(f"  {pid}：{len(meta['ids'])} 款，{size/1024:.0f} KiB，校验通过")
        if no_run:
            return {}
        destination = output_root(out_root)
        destination.mkdir(parents=True, exist_ok=True)
        releases = {}
        with tempfile.TemporaryDirectory(prefix=".publishing-", dir=destination) as tmp:
            pending = Path(tmp) / "next"
            for target, pairs in paths.items():
                folder = pending / target
                folder.mkdir(parents=True)
                staged = []
                used = {}
                for pid, path in pairs:
                    copy = folder / (zip_stem(jobs[pid], target) + ".zip")
                    if copy.name in used:
                        raise ValueError(f"发布 zip 重名：{copy.name}（{used[copy.name]} / {pid}）")
                    used[copy.name] = pid
                    shutil.copyfile(path, copy)
                    staged.append((pid, copy))
                if prepare_sets:
                    prepare_sets(staged)
                releases[target] = [(pid, destination / target / p.name) for pid, p in staged]
            publish(pending, destination, releases, install)
        return releases
    finally:
        if not no_run:
            # 只清理由本次 mkdtemp 创建的工程，不删除用户已有的同名目录。
            try:
                shutil.rmtree(work)
            except OSError as exc:
                log(f"暂存清理失败 {work}：{exc}")


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("dirs", type=Path, nargs="+", help="一个或多个已转换目录，必须包含 bake.json")
    ap.add_argument("--pack-id", help="单包时可显式核对 ID")
    ap.add_argument("--no-run", action="store_true", help="只搭隔离工程，不启动 Unity")
    add_options(ap)
    args = ap.parse_args()
    inputs = []
    for src in args.dirs:
        pid = json.loads((src / "bake.json").read_text(encoding="utf-8-sig")).get("packId")
        if args.pack_id is not None and (len(args.dirs) != 1 or pid != args.pack_id):
            raise SystemExit(f"包 ID 与 bake.json 不一致: {args.pack_id} != {pid}")
        inputs.append((pid, src.resolve()))
    releases = build_many(inputs, unity=args.unity, platform=args.platform, out_root=args.out,
                          install=args.install_streaming, no_run=args.no_run, log=lambda s: print(s, flush=True))
    for pairs in releases.values():
        for _, path in pairs:
            print(f"OUTPUT={path}")


if __name__ == "__main__":
    main()
