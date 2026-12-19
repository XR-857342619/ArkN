"""AbTileConvert 公共底座：UnityPy + LZ4AK 补丁、AB 加载、CAB 索引。

方舟的 AB 是 UnityFS v8 + 自定义 LZ4AK（comp=3），原生 UnityPy 会抛
`Custom compression or unimplemented LZHAM`，必须先打 `arkfx_merge` 的补丁。
"""
from __future__ import annotations

import json
import os
import sys
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1]
if str(TOOLS) not in sys.path:
    sys.path.insert(0, str(TOOLS))

import arkfx_merge as am  # noqa: E402

_PATCHED = False


def unitypy():
    global _PATCHED
    import UnityPy
    if not _PATCHED:
        am.patch_unitypy(True)
        _PATCHED = True
    return UnityPy


def load(path):
    """读一个 AB / .dat，返回 UnityPy Environment。"""
    return unitypy().load(str(path))


def cab_names(path):
    """只读 blocksInfo，返回包内 SerializedFile 名（含 .resS）。"""
    return am.bundle_cab_names(str(path))


def index_providers(roots, cache=None, force=False):
    """CAB 名 -> [提供它的 .ab 路径]。`roots` 可以是目录或文件列表。"""
    if cache and Path(cache).exists() and not force:
        return json.loads(Path(cache).read_text(encoding="utf-8"))
    files = []
    for root in roots:
        p = Path(root)
        if p.is_file():
            files.append(p)
            continue
        for dp, _dn, fn in os.walk(p):
            files += [Path(dp) / f for f in fn if f.lower().endswith((".ab", ".bin"))]
    index = {}
    for f in files:
        for cab in cab_names(f):
            if cab.endswith(".resS"):
                continue
            index.setdefault(cab, []).append(str(f))
    if cache:
        Path(cache).parent.mkdir(parents=True, exist_ok=True)
        Path(cache).write_text(json.dumps(index, indent=1), encoding="utf-8")
    return index


def pick_provider(paths):
    """同一个 CAB 可能有多份提供者（anon/ 下常留历史版本），取修改时间最新的。"""
    return max(paths, key=lambda p: os.path.getmtime(p)) if paths else None
