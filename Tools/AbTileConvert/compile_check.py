#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""不启动 Unity 的编译自检：直接用 Unity 自带的 Roslyn 把
Assembly-CSharp + Assembly-CSharp-Editor 编译成两个临时 DLL。

为什么不用 Unity 批处理：批处理会抢工程锁、触发资源导入，改动脚本后跑一次要几十秒到几分钟；
这里只做“语法 / 类型 / 引用”检查，0.2 s 出结果，改完脚本立刻能知道有没有编译错。

用法：
    python Tools/AbTileConvert/compile_check.py            # 只检查
    python Tools/AbTileConvert/compile_check.py -v         # 打印完整 csc 输出

做法：
  1. 读工程里 Unity 生成的 Assembly-CSharp.csproj / Assembly-CSharp-Editor.csproj，
     取它们的 <Compile Include> 与 <Reference><HintPath>（引用路径全是绝对路径，指向 Unity 安装目录）；
  2. 用这些 csproj 出现过的目录做 glob 补全新文件 / 剔除已删除文件（csproj 可能是上次刷新时生成的）；
  3. 调 Editor/Data/DotNetSdkRoslyn/csc.dll（dotnet 运行）先编运行时、再编编辑器程序集。

退出码 0 = 编译通过。
"""
import glob
import io
import os
import re
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
# 编译顺序：Unity 的四个标准程序集（Assets/Plugins 下的脚本进 firstpass，编辑器目录进 Editor 程序集）
PROJECTS = [
    ("Assembly-CSharp-firstpass.csproj", "Assembly-CSharp-firstpass"),
    ("Assembly-CSharp.csproj", "Assembly-CSharp"),
    ("Assembly-CSharp-Editor-firstpass.csproj", "Assembly-CSharp-Editor-firstpass"),
    ("Assembly-CSharp-Editor.csproj", "Assembly-CSharp-Editor"),
]
UNITY_CANDIDATES = [
    r"D:/Program Files/Unity 2021.3.39f1/Editor/Data",
    r"C:/Program Files/Unity/Editor/Data",
]


def unity_data_dir():
    env = os.environ.get("UNITY_DATA")
    if env and os.path.isdir(env):
        return env
    for c in UNITY_CANDIDATES:
        if os.path.isdir(c):
            return c
    raise SystemExit("找不到 Unity 安装目录，请设置环境变量 UNITY_DATA 指向 <Unity>/Editor/Data")


def read(path):
    return io.open(path, encoding="utf-8-sig", errors="replace").read()


def parse_csproj(path):
    s = read(path)
    compile_items = [p.replace("\\", "/") for p in re.findall(r'<Compile Include="([^"]+)"', s)]
    refs = [h.replace("\\", "/") for h in re.findall(r"<HintPath>([^<]+)</HintPath>", s)]
    defines = re.search(r"<DefineConstants>([^<]+)</DefineConstants>", s)
    return compile_items, refs, (defines.group(1) if defines else "")


def collect_sources(name_rel, own, others):
    """csproj 条目为准，再按这些条目所在目录补全新文件 / 剔除已删除文件。"""
    keep = [p for p in own if os.path.isfile(os.path.join(ROOT, p))]
    dirs = sorted({os.path.dirname(p) for p in own})
    claimed = {p.lower() for p in own}
    for other in others:
        claimed |= {p.lower() for p in other}
    extra = []
    for d in dirs:
        for f in glob.glob(os.path.join(ROOT, d, "*.cs")):
            rel = os.path.relpath(f, ROOT).replace("\\", "/")
            if rel.lower() in claimed:
                continue
            if "/Editor/" in rel and name_rel.endswith("Assembly-CSharp"):
                continue  # 编辑器目录的脚本归 Editor 程序集
            extra.append(rel)
            claimed.add(rel.lower())
    return sorted(set(keep + extra))


def run_csc(csc_dll, args, verbose, rsp_path):
    """命令行会被 500+ 源文件撑爆（WinError 206），统一走 csc 的 @响应文件。"""
    with io.open(rsp_path, "w", encoding="utf-8", newline=chr(10)) as fh:
        for a in args:
            fh.write(('"%s"' % a if (" " in a or ";" in a) else a) + chr(10))
    cmd = ["dotnet", csc_dll, "@" + rsp_path]
    p = subprocess.run(cmd, capture_output=True, text=True)
    out = (p.stdout or "") + (p.stderr or "")
    if verbose or p.returncode != 0:
        sys.stdout.write(out)
    return p.returncode


def main():
    verbose = "-v" in sys.argv
    data = unity_data_dir()
    csc = os.path.join(data, "DotNetSdkRoslyn", "csc.dll")
    if not os.path.isfile(csc):
        raise SystemExit("找不到 Roslyn：%s" % csc)

    parsed = {}
    for rel, name in PROJECTS:
        path = os.path.join(ROOT, rel)
        if not os.path.isfile(path):
            if rel.endswith("-firstpass.csproj"):
                continue  # 工程没有 firstpass 脚本时 Unity 不生成该 csproj
            raise SystemExit("缺少 %s（用 Unity 打开一次工程刷新 csproj）" % rel)
        parsed[name] = parse_csproj(path)

    all_sources = {n: v[0] for n, v in parsed.items()}
    outdir = os.environ.get("COMPILE_CHECK_OUT") or tempfile.mkdtemp(prefix="csc-check-")
    os.makedirs(outdir, exist_ok=True)

    built = {}
    for rel, name in PROJECTS:
        if name not in parsed:
            continue
        own, refs, defines = parsed[name]
        other_sets = [v for k, v in all_sources.items() if k != name]
        sources = collect_sources(rel, own, other_sets)
        if not sources:
            raise SystemExit("%s 没有源文件" % rel)

        # 引用的程序集一律用本次刚编出来的产物（而不是 Library 里的旧 DLL）
        ref_paths = []
        for r in refs:
            if os.path.basename(r).startswith("Assembly-CSharp"):
                continue
            path = r if os.path.isabs(r) else os.path.join(ROOT, r)
            if os.path.isfile(path):
                ref_paths.append(path)
        for prev, dll in built.items():
            ref_paths.append(dll)
        ref_paths = sorted(set(ref_paths))

        args = [
            "-nologo", "-target:library", "-langversion:9.0", "-nowarn:0169,0414,0649,0219,1701,1702",
            "-define:" + defines,
            "-out:" + os.path.join(outdir, name + ".dll"),
        ]
        args += ["-r:" + r for r in ref_paths]
        # 用相对路径喂源文件，避免命令行过长时更难读
        args += [os.path.join(ROOT, s) for s in sources]
        print("[%s] %d 个源文件, %d 个引用 ..." % (name, len(sources), len(ref_paths)), end="", flush=True)
        code = run_csc(csc, args, verbose, os.path.join(outdir, name + ".rsp"))
        if code != 0:
            print(" 失败")
            return code
        print(" 通过")
        built[name] = os.path.join(outdir, name + ".dll")
    return 0


if __name__ == "__main__":
    sys.exit(main())
