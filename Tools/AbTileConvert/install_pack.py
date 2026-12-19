"""地块皮肤包安装器 —— 把皮肤包 zip 批量装进游戏（纯标准库，可打包成单文件 exe）。

安装位置（与游戏运行时一致）：
    <工程>\\Assets\\StreamingAssets\\CustomizationModel\\<packId>\\
    <游戏>_Data\\StreamingAssets\\CustomizationModel\\<packId>\\
    ├─ pack.json
    └─ tiles_<packId>.bundle

用法（exe 与 python 都支持）：
    SkinPackInstaller.exe a.zip b.zip          # 直接把 zip 拖到 exe 上，或命令行传路径
    SkinPackInstaller.exe --dir <zip 目录>      # 装目录下所有 zip
    SkinPackInstaller.exe --list                # 看已安装的包
    SkinPackInstaller.exe --verify              # 校验已安装包（SHA-256）
    SkinPackInstaller.exe --uninstall <packId>  # 卸载
    SkinPackInstaller.exe                        # 无参数：交互菜单

选项：--target <目录> 指定 StreamingAssets/CustomizationModel 目录；--force 覆盖同名包；--dry-run 只检查不落地；
      --prune 完整安装后按 .packset.json 确认移出退役分片，原包保留在 .skin-backups 下。
      --streaming <工程根> 装到 <工程>/Assets/StreamingAssets/CustomizationModel。
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import stat
import sys
import tempfile
import time
import zipfile
from pathlib import Path

# 控制台编码兜底：GBK 等编码打印不了 ✔/✘ 之类字符时替换掉，而不是抛 UnicodeEncodeError
for _s in (sys.stdout, sys.stderr):
    try:
        _s.reconfigure(errors="replace")
    except Exception:                                          # noqa: BLE001
        pass

ID_RE = re.compile(r"\A[a-z0-9][a-z0-9_-]{0,47}\Z")
PLATFORM = "StandaloneWindows64"
BUNDLE_FMT = "tiles_{}.bundle"


STREAMING = Path("StreamingAssets/CustomizationModel")


def project_target(project):
    return Path(project) / "Assets" / STREAMING


def default_target():
    """优先使用工具所在的 Unity 工程，独立 EXE 可与游戏放在同一目录。"""
    program = Path(sys.executable if getattr(sys, "frozen", False) else __file__).absolute()
    for start in dict.fromkeys([program.parent, Path.cwd()]):
        for folder in (start, *start.parents):
            if (folder / "Assets").is_dir() and (folder / "ProjectSettings/ProjectVersion.txt").is_file():
                return project_target(folder)
            if folder.name.endswith("_Data") and (folder / "StreamingAssets").is_dir():
                return folder / STREAMING
        players = [p for p in start.glob("*_Data") if (p / "StreamingAssets").is_dir()
                   and (start / (p.name[:-5] + ".exe")).is_file()]
        if len(players) == 1:
            return players[0] / STREAMING
        if players:
            break
    raise ValueError("无法唯一定位工程或游戏，请用 --streaming <工程根> 或 --target <…/StreamingAssets/CustomizationModel>")


def installation_root(target):
    root = checked_root(target)
    if root.parts[-2:] != STREAMING.parts:
        raise ValueError("安装目录必须为 StreamingAssets/CustomizationModel")
    return root


def backup_root(root):
    # 备份和暂存不能随 StreamingAssets 一起进入构建。
    parent = root.parent.parent
    return (parent.parent if parent.name == "Assets" else parent) / BACKUPS


UNITY = "2021.3.39f1"
BACKUPS = ".skin-backups"
DEVICE = re.compile(r"con|prn|aux|nul|com[0-9]|lpt[0-9]")
SHA = re.compile(r"[0-9a-f]{64}")


def validate_id(pid):
    if not isinstance(pid, str) or not ID_RE.fullmatch(pid) or DEVICE.fullmatch(pid) or pid.lower() == "android":
        raise ValueError(f"包 ID 不合法：{pid!r}")
    return pid


def unique_keys(pairs):
    obj = dict(pairs)
    if len(obj) != len(pairs):
        raise ValueError("JSON 有重复字段")
    return obj


def manifest(raw, pid, platform=PLATFORM):
    validate_id(pid)
    if len(raw) > 65536:
        raise ValueError("pack.json 超过 64 KiB")
    m = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique_keys)
    if not isinstance(m, dict) or m.get("packId") != pid:
        raise ValueError(f"{pid} 的目录和 packId 不一致")
    if type(m.get("version")) is not int or m["version"] != 1 or m.get("platform") != platform or m.get("unity") != UNITY:
        raise ValueError(f"{pid} 需要 version=1、{platform}、Unity {UNITY}")
    ids = m.get("ids")
    if (not isinstance(ids, list) or not 1 <= len(ids) <= 128
            or any(not isinstance(i, str) or not ID_RE.fullmatch(i) for i in ids) or len(set(ids)) != len(ids)):
        raise ValueError(f"{pid} 的 ids 不合法")
    if not isinstance(m.get("sha256"), str) or not SHA.fullmatch(m["sha256"]):
        raise ValueError(f"{pid} 缺少有效 SHA-256")
    return m


def digest(stream, output=None):
    h = hashlib.sha256()
    for chunk in iter(lambda: stream.read(1024 * 1024), b""):
        h.update(chunk)
        if output is not None:
            output.write(chunk)
    return h.hexdigest()


def check_zip(zip_path, stage=None, *, platform=PLATFORM):
    """只读取两个约定的成员，不用压缩包提供的路径写文件。"""
    with zipfile.ZipFile(zip_path) as zf:
        entries = zf.infolist()
        names = [e.filename for e in entries]
        manifests = [n for n in names if n.endswith("/pack.json")]
        if len(manifests) != 1:
            raise ValueError("应有且仅有一份 <packId>/pack.json")
        name = manifests[0]
        pid = validate_id(name[:-len("/pack.json")])
        leaf = BUNDLE_FMT.format(pid)
        bundle = f"{pid}/{leaf}"
        if (len(names) != len(set(names)) or bundle not in names or set(names) - {name, bundle, pid + "/"}
                or any(e.orig_filename != e.filename or stat.S_ISLNK(e.external_attr >> 16) for e in entries)):
            raise ValueError(f"{pid} 的 zip 目录结构不合法")
        if zf.getinfo(name).file_size > 65536 or not zf.getinfo(bundle).file_size:
            raise ValueError("清单过大或 bundle 为空")
        raw = zf.read(name)
        m = manifest(raw, pid, platform)
        if stage is not None:
            if stage.name != pid:
                raise ValueError("预检后 ZIP 的包 ID 发生变化")
            stage.mkdir()
            with (stage / "pack.json").open("xb") as out:
                out.write(raw)
        with zf.open(bundle) as src:
            if stage is None:
                actual = digest(src)
            else:
                with (stage / leaf).open("xb") as out:
                    actual = digest(src, out)
        if actual != m["sha256"]:
            raise ValueError(f"{pid} 的 bundle SHA-256 不匹配")
        return pid, m, zf.getinfo(bundle).file_size


def inspect_path(path, directory=True):
    """lstat 也能发现断开的符号链接及 Windows 的目录联接。"""
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        raise ValueError(f"拒绝链接或重解析点：{path}")
    if not (stat.S_ISDIR if directory else stat.S_ISREG)(info.st_mode):
        raise ValueError(f"路径类型不符：{path}")
    return True


def checked_root(target):
    root = Path(target).absolute()
    if root == root.parent or ".." in root.parts:
        raise ValueError(f"请明确指定非根安装目录：{root}")
    for parent in (*reversed(root.parents), root):
        inspect_path(parent)
    if root.resolve() != root:
        raise ValueError(f"安装目录解析到其他位置：{root}")
    return root


def read_pack(root, pid, verify=True, *, platform=PLATFORM):
    """只接管直属目录中的标准包。OBJ、主题包、混放目录一律不动。"""
    folder = root / validate_id(pid)
    if not inspect_path(folder):
        return None
    resolved = folder.resolve(strict=True)
    if resolved.parent != root or resolved.name != pid:
        raise ValueError(f"包目录不匹配：{folder}")
    bundle = BUNDLE_FMT.format(pid)
    required = {"pack.json", bundle}
    files = {p.name for p in folder.iterdir()}
    if not required <= files or files - required - {f + ".meta" for f in required}:
        raise ValueError(f"{folder} 缺文件或含其他内容，拒绝操作")
    for filename in files:
        if not inspect_path(folder / filename, directory=False):
            raise ValueError(f"{folder} 文件已变化")
    with (folder / "pack.json").open("rb") as src:
        m = manifest(src.read(65537), pid, platform)
    if verify:
        with (folder / bundle).open("rb") as src:
            if not os.fstat(src.fileno()).st_size or digest(src) != m["sha256"]:
                raise ValueError(f"{pid} 的已装 bundle 损坏")
    return m


def scan(target, verify):
    root = installation_root(target)
    if not root.exists():
        return
    for d in sorted(root.iterdir()):
        if not ID_RE.fullmatch(d.name) or DEVICE.fullmatch(d.name):
            continue
        try:
            if not d.is_dir() or not inspect_path(d):
                continue
            if not (d / "pack.json").exists() and not (d / BUNDLE_FMT.format(d.name)).exists():
                continue
            yield d.name, read_pack(root, d.name, verify)
        except (OSError, ValueError) as exc:
            print(f"  [无法识别] {d.name}：{exc}")
            yield d.name, None


def installed(target):
    return [(pid, len(m["ids"]), bool(m.get("displayNames")), m["platform"])
            for pid, m in scan(target, False) if m]


def verify_installed(target):
    ok = bad = 0
    for pid, m in scan(target, True):
        if m:
            print(f"  [OK] {pid}：{len(m['ids'])} 款")
            ok += 1
        else:
            bad += 1
    return ok, bad


def confirm(prompt):
    try:
        return input(prompt + " [y/N] ").strip().lower() in ("y", "yes")
    except EOFError:
        return False


def move_folder(src, dst):
    # 同一文件系统内移动。回滚时也禁止覆盖其他进程创建的目录。
    checked_root(src.parent)
    checked_root(dst.parent)
    if not inspect_path(src) or inspect_path(dst):
        raise ValueError(f"目录已变化，无法移动 {src} → {dst}")
    src.rename(dst)


def commit(root, changes, originals):
    """changes 为待写的包，originals 为覆盖或移出的已验证包。只移动目录，绝不递归删除。"""
    commit_platforms(root, {PLATFORM: (changes, originals)})


def platform_root(root, platform):
    if platform not in (PLATFORM, "Android"):
        raise ValueError(f"不支持的平台 {platform}")
    return checked_root(root / "Android" if platform == "Android" else root)


def commit_platforms(root, plans):
    """双端安装共享暂存和回滚序列，Windows 仍使用原有的平铺目录。"""
    plans = {k: v for k, v in plans.items() if any(v)}
    if not plans:
        return
    root = installation_root(root)
    root.mkdir(parents=True, exist_ok=True)
    checked_root(root)
    if root.parent.parent.name == "Assets" and (root.parents[2] / "Library/TileSkinBuildSwap/pending.json").exists():
        raise ValueError("正在隔离构建资源，请先恢复工程目录")
    backups = backup_root(root)
    created_backups = not inspect_path(backups)
    if created_backups:
        backups.mkdir(parents=True)
    checked_root(backups)
    job = Path(tempfile.mkdtemp(prefix=time.strftime("%Y%m%d-%H%M%S-"), dir=backups))
    stage, old = job / "stage", job / "old"
    stage.mkdir()
    old.mkdir()
    moved = []
    try:
        operations = []
        for platform, (changes, originals) in plans.items():
            dest_root = platform_root(root, platform)
            dest_root.mkdir(exist_ok=True)
            pending, backup = platform_root(stage, platform), platform_root(old, platform)
            pending.mkdir(exist_ok=True)
            if originals:
                backup.mkdir(exist_ok=True)
            for pid in dict.fromkeys([*changes, *originals]):
                validate_id(pid)
                if pid in changes:
                    path, expected, _ = changes[pid]
                    dest = pending / pid
                    if (check_zip(path, dest, platform=platform)[1] != expected
                            or read_pack(pending, pid, platform=platform) != expected):
                        raise ValueError(f"{pid} 的安装文件在预检后发生变化")
                    if pid in originals:
                        for name in ("pack.json.meta", BUNDLE_FMT.format(pid) + ".meta"):
                            meta = dest_root / pid / name
                            if inspect_path(meta, directory=False):
                                with meta.open("rb") as src, (dest / name).open("xb") as out:
                                    shutil.copyfileobj(src, out)
                operations.append((platform, pid, dest_root, pending, backup))
        for platform, pid, dest_root, pending, backup in operations:
            changes, originals = plans[platform]
            checked_root(dest_root)
            if read_pack(dest_root, pid, platform=platform) != originals.get(pid):
                raise ValueError(f"{pid} 在操作期间发生变化")
            if pid in originals:
                move_folder(dest_root / pid, backup / pid)
                moved.append((backup / pid, dest_root / pid))
            if pid in changes:
                move_folder(pending / pid, dest_root / pid)
                moved.append((dest_root / pid, pending / pid))
                if read_pack(dest_root, pid, platform=platform) != changes[pid][1]:
                    raise ValueError(f"{pid} 安装后校验失败")
    except (Exception, KeyboardInterrupt) as exc:
        errors = []
        for src, dst in reversed(moved):
            try:
                move_folder(src, dst)
            except Exception as rollback:
                errors.append(str(rollback))
        status = "回滚未完成：" + "，".join(errors) if errors else "已回滚"
        raise RuntimeError(f"{exc}。{status}，请检查暂存目录 {job}") from exc
    if any(originals for _, originals in plans.values()):
        print(f"  [备份] {old}")
    for d in ([stage / "Android"] if "Android" in plans else []) + ([stage, old, job, backups] if created_backups else [stage, old, job]):
        try:
            d.rmdir()  # 只收空目录，保留有内容的备份。
        except OSError:
            pass


def prune_candidates(root, batch):
    """只接受发布清单明确声明的整套 ZIP 和历史空分片。缺片、跨版本拼装均拒绝。"""
    groups = {}
    for pid, (path, _, _) in batch.items():
        base, _, part = pid.rpartition("_")
        if not base.startswith("theme_") or not re.fullmatch("[a-z]+", part):
            raise ValueError(f"{pid} 不是注册表主题分片")
        groups.setdefault(base, {})[pid] = path
    candidates = {}
    for base, paths in groups.items():
        folders = {p.absolute().parent for p in paths.values()}
        if len(folders) != 1:
            raise ValueError(f"{base} 分片必须来自同一目录")
        file = folders.pop() / (base + ".packset.json")
        if not inspect_path(file, directory=False):
            raise ValueError(f"缺少 {file.name}")
        data = json.loads(file.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_keys)
        if (not isinstance(data, dict) or data.get("version") != 1 or data.get("base") != base
                or not isinstance(data.get("packs"), dict) or set(data["packs"]) != set(paths)
                or not isinstance(data.get("retired"), dict)):
            raise ValueError(f"{file.name} 清单无效或未提供完整分片")
        for pid, path in paths.items():
            with path.open("rb") as src:
                if digest(src) != data["packs"][pid]:
                    raise ValueError(f"{pid} 与发布清单中的 ZIP 不一致")
        for pid, ids in data["retired"].items():
            if (not re.fullmatch(re.escape(base) + "_[a-z]+", pid) or pid in batch
                    or not isinstance(ids, list) or not 1 <= len(ids) <= 128
                    or any(not isinstance(i, str) or not ID_RE.fullmatch(i) for i in ids)):
                raise ValueError(f"{file.name} 退役分片记录无效")
            current = read_pack(root, pid)
            if current:
                if not set(current["ids"]).issubset(ids):
                    raise ValueError(f"{pid} 的模型与退役记录不符")
                candidates[pid] = current
    return candidates


def run_batch(zips, target, force=False, dry_run=False, prune=False):
    root = installation_root(target)
    batch, changes, originals = {}, {}, {}
    for path in zips:
        pid, m, size = check_zip(path)
        if pid in batch:
            other = batch[pid][0]
            if other.stat().st_mtime_ns >= path.stat().st_mtime_ns:
                print(f"  [跳过] 同包 ID 的旧文件 {path.name}")
                continue
            print(f"  [跳过] 同包 ID 的旧文件 {other.name}")
        batch[pid] = path, m, size
    skipped = len(batch) != len(zips)
    for pid, item in batch.items():
        path, m, size = item
        current = read_pack(root, pid)
        if current and not force:
            why = "已是最新" if current == m else "内容不同，加 --force 覆盖"
            print(f"  [跳过] {pid} {why}")
            skipped = True
            continue
        if current:
            originals[pid] = current
        changes[pid] = item
        print(f"  [拟{'覆盖' if current else '安装'}] {pid}（{len(m['ids'])} 款，{size / 1024:.0f} KB）")
        if m.get("displayNames") is not None and len(m["displayNames"]) != len(m["ids"]):
            print(f"  [提示] {path.name} 的显示名数量与模型数不一致")
    if changes:
        inspect_path(backup_root(root))
    candidates = {}
    if prune:
        if skipped:
            print("  [不清理] 本批有跳过的包")
        else:
            try:
                candidates = prune_candidates(root, batch)
            except (ValueError, OSError) as exc:
                print(f"  [不清理] {exc}")
    if dry_run:
        if candidates:
            print("  [拟移入备份] " + "、".join(sorted(candidates)))
        return len(changes)

    commit(root, changes, originals)
    if candidates:
        print("  [安装已完成] 以下清理单独执行")
        print("  [待移入备份的退役分片] " + "、".join(sorted(candidates)))
        if confirm("确认移出以上分片？"):
            if any(read_pack(root, pid) != item[1] for pid, item in batch.items()):
                raise ValueError("新装包已变化，取消清理")
            commit(root, {}, candidates)
            print(f"  [清理] 已移入备份 {len(candidates)} 包")
        else:
            print("  [不清理] 未确认，已保留原分片")
    return len(changes)


def install(zip_path, target, force=False, dry_run=False):
    path = Path(zip_path)
    try:
        if run_batch([path], target, force, dry_run):
            return "ok", f"{path.name} " + ("可安装" if dry_run else "已安装")
        return "skip", f"{path.name} 已有同名包"
    except Exception as exc:
        return "fail", f"{path.name}：{exc}"


def do_install(args, target):
    try:
        zips = [Path(p) for p in args.zips]
        for d in args.dir or []:
            if not Path(d).is_dir():
                raise ValueError(f"找不到目录 {d}")
            zips.extend(sorted(Path(d).glob("*.zip")))
        if not zips:
            raise ValueError("没有给出 zip（把 zip 拖到 exe 上，或用 --dir 指定目录）")
        print(f"安装目录：{target}")
        count = run_batch(zips, target, args.force, args.dry_run, args.prune)
        print(("预演，未写入。可安装" if args.dry_run else "完成。已安装") + f" {count}，跳过 {len(zips) - count}")
        if count and not args.dry_run:
            print("请重启游戏（或重新进入 Play），在皮肤笔刷的「自定义」里查看。")
        return 0
    except Exception as exc:
        print(f"  [失败] {exc}")
        return 1


def do_list(target):
    rows = installed(target)
    print(f"安装目录：{target}")
    if not rows:
        print("  （空）")
        return 0
    for name, ids, has_cn, plat in rows:
        print(f"  {name:<34} {ids:>3} 款  {'有中文名' if has_cn else '无中文名'}  {plat}")
    return 0


def do_uninstall(args, target):
    try:
        pid = validate_id(args.uninstall)
        root = installation_root(target)
        current = read_pack(root, pid)
        if not current:
            raise ValueError(f"未安装：{pid}")
        inspect_path(backup_root(root))
        if args.dry_run:
            print(f"  [预演] 拟卸载 {root / pid}，未写入")
            return 0
        if not args.force and not confirm(f"确认卸载 {root / pid} 并移入备份？"):
            print("已取消")
            return 0
        commit(root, {}, {pid: current})
        print(f"已卸载 {pid}")
        return 0
    except Exception as exc:
        print(f"  [失败] {exc}")
        return 1


def menu(target):
    while True:
        rows = installed(target)
        print("\n==== 地块皮肤包安装器 ====")
        print(f"安装目录：{target}")
        print(f"已安装：{len(rows)} 个" + ("（" + "、".join(r[0] for r in rows[:4]) + ("…" if len(rows) > 4 else "") + "）" if rows else ""))
        print("  [1] 安装 zip（输入路径，多个用空格分隔）")
        print("  [2] 安装某个目录下的全部 zip")
        print("  [3] 列出已安装")
        print("  [4] 校验已安装")
        print("  [5] 卸载某个包")
        print("  [6] 覆盖安装（备份同名包，保留其他分片）")
        print("  [0] 退出")
        choice = input("> ").strip()
        if choice == "1":
            paths = input("zip 路径：").strip().strip('"').split('" "')
            paths = [p.strip('"') for p in paths if p.strip()]
            args = argparse.Namespace(zips=paths, dir=None, force=False, dry_run=False, prune=False)
            do_install(args, target)
        elif choice == "2":
            d = input("目录：").strip().strip('"')
            args = argparse.Namespace(zips=[], dir=[d], force=False, dry_run=False, prune=False)
            do_install(args, target)
        elif choice == "3":
            do_list(target)
        elif choice == "4":
            verify_installed(target)
        elif choice == "6":
            d = input("zip 目录（留空=逐个输入路径）：").strip().strip('"')
            if d:
                args = argparse.Namespace(zips=[], dir=[d], force=True, dry_run=False, prune=False)
                do_install(args, target)
            else:
                paths = input("zip 路径：").strip().strip('"')
                args = argparse.Namespace(zips=[paths], dir=None, force=True, dry_run=False, prune=False)
                do_install(args, target)
        elif choice == "5":
            name = input("包 ID：").strip()
            if name:
                args = argparse.Namespace(uninstall=name, force=False, dry_run=False)
                do_uninstall(args, target)
        elif choice == "0":
            return 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("zips", nargs="*", help="皮肤包 zip 路径（可多个）")
    ap.add_argument("--dir", action="append", help="扫描该目录下的 *.zip")
    ap.add_argument("--target", type=Path, help="指定完整的 StreamingAssets/CustomizationModel 目录")
    ap.add_argument("--streaming", type=Path, help="装到 <工程>/Assets/StreamingAssets/CustomizationModel")
    ap.add_argument("--force", action="store_true", help="覆盖已安装的包 / 卸载不确认")
    ap.add_argument("--dry-run", action="store_true", help="只校验不写入")
    ap.add_argument("--prune", action="store_true",
                    help="整套安装成功后，按 .packset.json 单独确认移出退役分片")
    ap.add_argument("--list", action="store_true")
    ap.add_argument("--verify", action="store_true")
    ap.add_argument("--uninstall", help="按包 ID 卸载")
    args = ap.parse_args()
    if not (args.zips or args.dir or args.uninstall is not None or args.list or args.verify) and (
            args.force or args.dry_run or args.prune):
        ap.error("请明确指定 zip、--dir 或 --uninstall")
    if args.target is not None and args.streaming is not None:
        ap.error("--target 与 --streaming 只能指定一个")
    installing = bool(args.zips or args.dir)
    if sum((args.list, args.verify, args.uninstall is not None, installing)) > 1:
        ap.error("安装、卸载、列表和校验一次只能执行一项")
    if args.prune and not installing:
        ap.error("--prune 只能与安装操作一起使用")

    target = args.target
    if args.streaming:
        target = project_target(args.streaming)
    if target is None:
        target = default_target()
    if args.list:
        return do_list(target)
    if args.verify:
        ok, bad = verify_installed(target)
        return 0 if bad == 0 else 1
    if args.uninstall is not None:
        return do_uninstall(args, target)
    if args.zips or args.dir:
        return do_install(args, target)
    return menu(target)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, OSError, EOFError) as exc:
        print(f"  [失败] {exc}")
        sys.exit(1)
