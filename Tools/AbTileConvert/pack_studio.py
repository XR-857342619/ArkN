"""皮肤包工作台：扫官方 AB → 选中 → 一键转成模拟器可用的皮肤包 zip。

两种入口（同一套扫描/转换逻辑）：
    python -B -X utf8 Tools/AbTileConvert/pack_studio.py                      # GUI（Tkinter）
    python -B -X utf8 Tools/AbTileConvert/pack_studio.py --list               # 列出可用的场景/装置
    python -B -X utf8 Tools/AbTileConvert/pack_studio.py --pick rogue6_5-1 --pick trap_156_dsshell
    python -B -X utf8 Tools/AbTileConvert/pack_studio.py --all --kind scene --limit 3

流程（每个选中项）：
    场景 AB  → convert.py        → Library/SkinAudit/abtile/<关卡>/        ┐
    装置 AB  → convert_trap.py   → Library/SkinAudit/abtile-devices/Common/ ┘→ bake.json
              → bake.py（隔离工程 + Unity 批处理 + 双端一致性校验）→ Release/CustomTiles/<平台>/<活动名>-<主题名>[-NNN]-<win|android>.zip

持久化 registry/*.json 请与脚本一起保管。名称映射配置（都在同目录）：
    stage_names.json   场景 → 章节/活动（`stage_names.py` 从 ArknightsGameData 生成）
    trap_index.json    装置 → AB/地址/材质（`trap_index.py` 扫描 arts/maps/**/trap 生成）
"""
from __future__ import annotations

import argparse
import json
import os
import queue
import re
import subprocess
import sys
import threading
from pathlib import Path

import bake

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
DEFAULT_GAME = Path("D:/Program Files/Hypergryph Launcher/games/Arknights")
PY = sys.executable
PY_FLAGS = ["-B", "-X", "utf8"]

# 场景目录里这些不是地图（干员密录 / 素材 / 光照等）
SKIP_PATTERNS = ("/memory/", "/promote/", "/guide/")
SKIP_SUFFIX = ("_exsettings", "_lighting_settings")
SKIP_KEYWORDS = ("lightingdata", "lightmap", "reflectionprobe", "done.", "lightingsettings")


# ---------------------------------------------------------------- 扫描

def ab_root_of(game_dir):
    """安装目录 → <Arknights_Data>/StreamingAssets/AB/Windows"""
    game_dir = Path(game_dir)
    for cand in [game_dir / "Arknights_Data/StreamingAssets/AB/Windows",
                 game_dir / "StreamingAssets/AB/Windows",
                 game_dir]:
        if (cand / "scenes").is_dir():
            return cand
    return None


def load_json(path):
    p = Path(path)
    return json.loads(p.read_text(encoding="utf-8")) if p.exists() else {}


def scan_scenes(ab_root, include_unmapped=False):
    stages = load_json(HERE / "stage_names.json")
    root = Path(ab_root) / "scenes"
    items = []
    for dp, _dn, fn in os.walk(root):
        rel = dp.replace("\\", "/")
        if any(p in rel for p in SKIP_PATTERNS):
            continue
        for f in sorted(fn):
            if not f.endswith(".ab"):
                continue
            stem = f[:-3]
            if stem.endswith(SKIP_SUFFIX) or any(k in f.lower() for k in SKIP_KEYWORDS):
                continue
            info = stages.get(stem)
            if info is None and not include_unmapped:
                continue
            items.append(dict(
                kind="scene", name=stem, ab=os.path.join(dp, f),
                title=(info or {}).get("groupShort") or "（未映射）",
                note=(f"{(info or {}).get('stageCode') or ''} {(info or {}).get('stageName') or ''}").strip(),
                out=REPO / "Library/SkinAudit/abtile" / stem))
    return items


def scan_devices(include_unmapped=True):
    index = load_json(HERE / "trap_index.json")
    items = []
    for e in index:
        items.append(dict(kind="device", name=e["trap"], ab=e["files"][0] if e["files"] else "",
                          title="装置（通用）", note=", ".join(x.split(".")[-1] for x in e.get("materials", [])[:2]),
                          out=REPO / "Library/SkinAudit/abtile-devices/Common" / e["trap"]))
    return items


def scan_groups(ab_root):
    """把「能归类的关卡」聚合成章节/活动条目（默认列表粒度）。"""
    stages = load_json(HERE / "stage_names.json")
    have = set()
    for dp, _dn, fn in os.walk(Path(ab_root) / "scenes"):
        rel = dp.replace("\\", "/")
        if any(p in rel for p in SKIP_PATTERNS):
            continue
        for f in fn:
            if f.endswith(".ab") and not f[:-3].endswith(SKIP_SUFFIX) and not any(k in f.lower() for k in SKIP_KEYWORDS):
                have.add(f[:-3])
    groups = {}
    for scene, info in stages.items():
        if scene not in have:
            continue
        g = info.get("groupId") or "?"
        d = groups.setdefault(g, dict(kind="group", name=g, title=info.get("groupShort") or info.get("groupName") or g,
                                      scenes=[], out=None))
        d["scenes"].append(scene)
    for g in groups.values():
        g["note"] = f"{len(g['scenes'])} 关"
        g["scenes"].sort()
    return sorted(groups.values(), key=lambda x: x["name"])


def scan_unmapped(ab_root):
    """本地存在但 stage_names.json 里没有的关卡：按关卡单独列出。"""
    stages = load_json(HERE / "stage_names.json")
    have = set()
    for dp, _dn, fn in os.walk(Path(ab_root) / "scenes"):
        rel = dp.replace("\\", "/")
        if any(p in rel for p in SKIP_PATTERNS):
            continue
        for f in fn:
            if f.endswith(".ab") and not f[:-3].endswith(SKIP_SUFFIX) and not any(k in f.lower() for k in SKIP_KEYWORDS):
                have.add((f[:-3], os.path.join(dp, f)))
    out = []
    for stem, ab in sorted(have):
        if stem in stages:
            continue
        out.append(dict(kind="scene", name=stem, ab=ab, title="（未归类）", note="按关卡单独导出",
                        out=REPO / "Library/SkinAudit/abtile" / stem))
    return out


def scan_all(game_dir, kind="all", include_unmapped=False, flat=False):
    ab_root = ab_root_of(game_dir)
    if ab_root is None:
        raise SystemExit(f"找不到 AB 目录：{game_dir}")
    items = []
    if kind in ("all", "scene"):
        if flat:
            items += scan_scenes(ab_root, include_unmapped)
        else:
            items += scan_groups(ab_root)
            items += scan_unmapped(ab_root)
    if kind in ("all", "device"):
        items += scan_devices()
    for item in items:
        item["ab_root"] = ab_root.resolve()
    return items


# ---------------------------------------------------------------- 转换

def find_pack_id(out_dir):
    """从 bake.json / report.json 读 packId。"""
    for name, key in (("bake.json", "packId"), ("report.json", None)):
        p = Path(out_dir) / name
        if not p.exists():
            continue
        d = load_json(p)
        if key and d.get(key):
            return d[key]
        naming = d.get("naming") or {}
        if naming.get("packId"):
            return naming["packId"]
    return None


def run(cmd, log=None, cwd=None):
    """跑一个子进程并把输出逐行交给 log。"""
    env = dict(os.environ, PYTHONIOENCODING="utf-8")
    proc = subprocess.Popen(cmd, cwd=str(cwd or REPO), stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            text=True, encoding="utf-8", errors="replace", env=env,
                            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    for line in proc.stdout:
        line = line.rstrip()
        if line and log:
            log(line)
    return proc.wait()


def convert_item(item, unity, out_root, do_bake=True, install_streaming=False, preview=False,
                 high_threshold=None, log=None, platform="both", from_cache=False):
    """返回 (ok, 说明或 zip 路径)。"""
    log = log or (lambda *_: None)
    log(f"── [{item['kind']}] {item['name']}  （{item['title']}）")
    if item["kind"] == "group":
        import theme_export
        unity_ok = Path(unity).exists()
        if do_bake and not unity_ok:
            return False, f"找不到 Unity：{unity}（只用 --no-bake 出中间产物）"
        try:
            res = theme_export.export_group(item["name"], unity=unity, do_bake=do_bake,
                                            ab_root=item["ab_root"], high_threshold=high_threshold,
                                            install_streaming=install_streaming, preview=preview,
                                            log=log, out_root=out_root, platform=platform,
                                            from_cache=from_cache)
        except Exception as exc:
            return False, f"章节导出失败: {exc}"
        if not res:
            return False, "该章节下没有可导出的主题"
        return True, f"产出 {len(res)} 包：" + "；".join(Path(z).name for _, z in res)
    if item["kind"] == "scene":
        cmd = [PY, *PY_FLAGS, str(HERE / "convert.py"), "--scene", item["ab"], "--out", str(item["out"])]
        cmd += ["--ab-root", str(item["ab_root"])]
        if preview:
            cmd.append("--preview")
        if high_threshold:
            cmd += ["--high-threshold", str(high_threshold)]
    else:
        cmd = [PY, *PY_FLAGS, str(HERE / "convert_trap.py"), "--trap", item["name"]]
    if from_cache and not (Path(item["out"]) / "bake.json").is_file():
        return False, "没有可用 bake.json，请先转换"
    if not from_cache and run(cmd, log) != 0:
        return False, "切块失败（见上方日志）"

    # 地形分类体检：整张图只判出高台或只判出低地，多半是地块厚度与默认阈值不匹配
    report_path = Path(item["out"]) / "report.json"
    if report_path.exists():
        kinds = (load_json(report_path).get("kinds_hit") or {})
        if item["kind"] == "scene" and kinds and (kinds.get("ground", 0) == 0 or kinds.get("high", 0) == 0):
            log(f"  ⚠ 地形分类可疑：ground={kinds.get('ground', 0)} high={kinds.get('high', 0)}"
                f"（可用 --high-threshold 数字 重试）")

    pack_id = find_pack_id(item["out"])
    if not pack_id:
        return False, "转换完成但读不到 packId"
    if from_cache and item["kind"] == "scene":
        import skin_registry
        if pack_id != skin_registry.scope_key(("scene", item["name"])):
            return False, "旧缓存的包 ID 与单关编号不一致，请先重新转换"
    if not do_bake:
        return True, f"已出中间产物（未打包）：{item['out']}"
    if not Path(unity).exists():
        return False, f"找不到 Unity：{unity}（只用 --no-bake 出中间产物）"

    cmd = [PY, *PY_FLAGS, str(HERE / "bake.py"), str(item["out"]), "--pack-id", pack_id,
           "--unity", str(unity)]
    if install_streaming:
        cmd.append("--install-streaming")
    cmd += ["--out", str(out_root), "--platform", platform]
    outputs = []

    def on_output(line):
        if line.startswith("OUTPUT="):
            outputs.append(line[7:])
        log(line)

    if run(cmd, on_output) != 0 or not outputs:
        return False, "打包失败（见上方日志）"
    return True, "；".join(outputs)


# ---------------------------------------------------------------- CLI

def cli(args):
    items = scan_all(args.game_dir, args.kind, args.include_unmapped, args.flat)
    if args.filter:
        pat = re.compile(args.filter, re.I)
        items = [i for i in items if pat.search(i["name"]) or pat.search(i["title"]) or pat.search(i["note"])]
    if args.list:
        print(f"{len(items)} 项（kind={args.kind}）")
        for i in items:
            print(f"  [{i['kind']:6s}] {i['name']:<38s} {i['title']:<14s} {i['note']}")
        return 0
    picked = items if args.all else [i for i in items if any(k.lower() in i["name"].lower() for k in args.pick)]
    if args.limit:
        picked = picked[: args.limit]
    if not picked:
        print("没有匹配项；用 --list 看可选列表")
        return 1
    if args.install_streaming and args.no_bake:
        print("注意：--install-streaming 需要先打包出 zip，和 --no-bake 同时给时不会安装")
    print(f"选中 {len(picked)} 项")
    ok = fail = 0
    for item in picked:
        good, msg = convert_item(item, args.unity, args.out, do_bake=not args.no_bake,
                                 install_streaming=args.install_streaming, preview=args.preview,
                                 high_threshold=args.high_threshold, log=print, platform=args.platform,
                                 from_cache=args.from_cache)
        print(("  ✔ " if good else "  ✘ ") + msg)
        ok += good
        fail += not good
    print(f"完成：成功 {ok}，失败 {fail}")
    return 0 if fail == 0 else 1


# ---------------------------------------------------------------- GUI

def gui(args):
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk

    root = tk.Tk()
    root.title("AbTileConvert 皮肤包工作台")
    root.geometry("1080x680")

    game_var = tk.StringVar(value=str(args.game_dir))
    unity_var = tk.StringVar(value=str(args.unity))
    kind_var = tk.StringVar(value="all")
    filter_var = tk.StringVar()
    unmapped_var = tk.BooleanVar(value=False)
    flat_var = tk.BooleanVar(value=False)
    bake_var = tk.BooleanVar(value=not args.no_bake)
    stream_var = tk.BooleanVar(value=args.install_streaming)
    cache_var = tk.BooleanVar(value=args.from_cache)
    target_labels = {"双平台": "both", "Windows": "windows", "Android": "android"}
    platform_var = tk.StringVar(value=next(k for k, v in target_labels.items() if v == args.platform))
    preview_var = tk.BooleanVar(value=False)
    status_var = tk.StringVar(value="就绪")

    top = ttk.Frame(root, padding=8)
    top.pack(fill="x")
    ttk.Label(top, text="游戏安装目录").grid(row=0, column=0, sticky="w")
    ttk.Entry(top, textvariable=game_var, width=62).grid(row=0, column=1, padx=4)

    def browse_game():
        d = filedialog.askdirectory(title="选择 Arknights 安装目录")
        if d:
            game_var.set(d)

    ttk.Button(top, text="浏览…", command=browse_game).grid(row=0, column=2)
    ttk.Label(top, text="Unity").grid(row=1, column=0, sticky="w", pady=(4, 0))
    ttk.Entry(top, textvariable=unity_var, width=62).grid(row=1, column=1, padx=4, pady=(4, 0))

    def browse_unity():
        f = filedialog.askopenfilename(title="选择 Unity.exe", filetypes=[("Unity", "Unity.exe"), ("exe", "*.exe")])
        if f:
            unity_var.set(f)

    ttk.Button(top, text="浏览…", command=browse_unity).grid(row=1, column=2, pady=(4, 0))

    ttk.Label(top, text="目标平台").grid(row=0, column=3, padx=(18, 4))
    ttk.Combobox(top, state="readonly", textvariable=platform_var, values=list(target_labels),
                 width=14).grid(row=0, column=4, sticky="w")
    ttk.Checkbutton(top, text="仅复用已有转换缓存", variable=cache_var).grid(
        row=1, column=3, columnspan=2, padx=(18, 4), sticky="w")

    bar = ttk.Frame(root, padding=(8, 0))
    bar.pack(fill="x")
    ttk.Label(bar, text="类型").pack(side="left")
    for text, val in (("全部", "all"), ("场景", "scene"), ("装置", "device")):
        ttk.Radiobutton(bar, text=text, value=val, variable=kind_var).pack(side="left", padx=2)
    ttk.Checkbutton(bar, text="展开到关卡", variable=flat_var, command=lambda: refresh()).pack(side="left", padx=(10, 0))
    ttk.Label(bar, text="过滤").pack(side="left", padx=(14, 2))
    ttk.Entry(bar, textvariable=filter_var, width=24).pack(side="left")
    ttk.Button(bar, text="扫描 / 刷新", command=lambda: refresh()).pack(side="left", padx=8)
    ttk.Button(bar, text="全选", command=lambda: tree.selection_set(tree.get_children())).pack(side="left")
    ttk.Button(bar, text="清空", command=lambda: tree.selection_remove(tree.get_children())).pack(side="left", padx=2)
    ttk.Button(bar, text="仅选场景", command=lambda: pick_kind("scene")).pack(side="left", padx=(8, 0))
    ttk.Button(bar, text="仅选装置", command=lambda: pick_kind("device")).pack(side="left", padx=2)

    mid = ttk.Frame(root, padding=8)
    mid.pack(fill="both", expand=True)
    cols = ("kind", "name", "title", "note")
    tree = ttk.Treeview(mid, columns=cols, show="headings", selectmode="extended")
    for c, w, t in (("kind", 70, "类型"), ("name", 360, "原包名"), ("title", 150, "章节 / 活动"),
                    ("note", 320, "备注")):
        tree.heading(c, text=t)
        tree.column(c, width=w, anchor="w")
    vs = ttk.Scrollbar(mid, orient="vertical", command=tree.yview)
    tree.configure(yscrollcommand=vs.set)
    tree.pack(side="left", fill="both", expand=True)
    vs.pack(side="right", fill="y")

    bot = ttk.Frame(root, padding=8)
    bot.pack(fill="x")
    ttk.Checkbutton(bot, text="打包成 zip（需 Unity）", variable=bake_var,
                    command=lambda: sync_install()).pack(side="left")
    stream_chk = ttk.Checkbutton(bot, text="同时安装到 StreamingAssets（随打包一起）", variable=stream_var)
    stream_chk.pack(side="left", padx=8)
    ttk.Checkbutton(bot, text="生成预览（纯 Python）", variable=preview_var).pack(side="left")
    run_btn = ttk.Button(bot, text="转换选中项", command=lambda: start())
    run_btn.pack(side="right")
    def open_output():
        folder = bake.output_root(args.out)
        folder.mkdir(parents=True, exist_ok=True)
        os.startfile(folder)
    ttk.Button(bot, text="打开输出目录", command=open_output).pack(side="right", padx=6)

    logbox = tk.Text(root, height=12, state="disabled", wrap="none")
    logbox.pack(fill="both", expand=False, padx=8, pady=(0, 4))
    ttk.Label(root, textvariable=status_var, anchor="w").pack(fill="x", padx=8, pady=(0, 6))

    state = dict(items=[])

    def sync_install():
        """安装到 StreamingAssets 需要先打包出 zip；没勾打包就禁用并取消该选项。"""
        if bake_var.get():
            stream_chk.configure(state="normal")
        else:
            stream_var.set(False)
            stream_chk.configure(state="disabled")

    def log(msg):
        logbox.configure(state="normal")
        logbox.insert("end", msg + "\n")
        logbox.see("end")
        logbox.configure(state="disabled")

    def refresh():
        try:
            items = scan_all(game_var.get(), kind_var.get(), unmapped_var.get(), flat_var.get())
        except SystemExit as e:
            messagebox.showerror("扫描失败", str(e))
            return
        state["items"] = items
        tree.delete(*tree.get_children())
        flt = filter_var.get().strip().lower()
        for i, it in enumerate(items):
            if flt and flt not in (it["name"] + it["title"] + it["note"]).lower():
                continue
            tree.insert("", "end", iid=str(i), values=(it["kind"], it["name"], it["title"], it["note"]))
        status_var.set(f"扫描到 {len(items)} 项（当前显示 {len(tree.get_children())}）")

    def pick_kind(kind):
        tree.selection_remove(tree.get_children())
        tree.selection_set([iid for iid in tree.get_children()
                            if tree.set(iid, "kind") == kind])

    def apply_filter(*_):
        refresh()

    filter_var.trace_add("write", apply_filter)

    def start():
        sel = tree.selection()
        if not sel:
            messagebox.showinfo("没有选择", "先在列表里选中一项或多项")
            return
        picked = [state["items"][int(i)] for i in sel]
        run_btn.configure(state="disabled")
        q = queue.Queue()
        options = dict(unity=unity_var.get(), out_root=args.out, do_bake=bake_var.get(),
                       install_streaming=stream_var.get(), preview=preview_var.get(),
                       platform=target_labels[platform_var.get()], from_cache=cache_var.get())
        log(f"开始转换 {len(picked)} 项，目标 {platform_var.get()} ...")

        def work():
            ok = fail = 0
            for n, item in enumerate(picked, 1):
                q.put(("status", f"[{n}/{len(picked)}] {item['name']} ..."))
                try:
                    good, msg = convert_item(item, **options, log=lambda m: q.put(("log", m)))
                except Exception as exc:
                    good, msg = False, str(exc)
                q.put(("log", ("  ✔ " if good else "  ✘ ") + msg))
                ok += good
                fail += not good
            q.put(("done", f"完成：成功 {ok}，失败 {fail}"))

        threading.Thread(target=work, daemon=True).start()

        def pump():
            try:
                while True:
                    kind, text = q.get_nowait()
                    if kind == "done":
                        status_var.set(text)
                        log(text)
                        run_btn.configure(state="normal")
                        return
                    if kind == "status":
                        status_var.set(text)
                    else:
                        log(text)
            except queue.Empty:
                pass
            root.after(120, pump)

        pump()

    sync_install()
    refresh()
    root.mainloop()
    return 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game-dir", type=Path, default=DEFAULT_GAME, help="原游戏安装目录")
    bake.add_options(ap)
    ap.add_argument("--from-cache", action="store_true", help="复用已有 Windows 转换结果，缺失时不重转")
    ap.add_argument("--kind", choices=["all", "scene", "device"], default="all")
    ap.add_argument("--list", action="store_true", help="只列出可选项")
    ap.add_argument("--filter", help="按名字过滤（正则）")
    ap.add_argument("--pick", action="append", default=[], help="按名字子串选中，可多次")
    ap.add_argument("--all", action="store_true", help="选中全部（配合 --kind/--filter/--limit）")
    ap.add_argument("--limit", type=int, help="最多处理 N 项")
    ap.add_argument("--include-unmapped", action="store_true", default=False,
                    help="场景里也列出未在 stage_names.json 里的（默认只列已映射）")
    ap.add_argument("--no-bake", action="store_true", help="只出中间产物，不打包")
    ap.add_argument("--preview", action="store_true")
    ap.add_argument("--high-threshold", default=None, help="地面/高台厚度分界（默认 auto）")
    ap.add_argument("--flat", action="store_true", help="列表展开到每一关（默认按章节/活动聚合）")
    ap.add_argument("--cli", action="store_true", help="不开 GUI（有 --list/--pick/--all 时自动 CLI）")
    args = ap.parse_args()
    headless = args.cli or args.list or args.pick or args.all
    return cli(args) if headless else gui(args)


if __name__ == "__main__":
    sys.exit(main())
