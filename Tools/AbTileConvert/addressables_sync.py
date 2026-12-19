"""按 GUID 同步 Addressables 组里的 `m_Address`（安全版，可重复执行）。

为什么不能简单做字符串替换：Unity 写 YAML 时会把**带空格的长地址折成多行**，例如

    m_Address: Assets/map/54/54/.../Combined
      Mesh (root# scene) 3

逐行改写只会改第一行，续行会变成孤立行 → Unity 报
`Parser Failure ... Expect ':' between key and value within mapping`。

本脚本按 `m_GUID → 现路径` 重建整条 `m_Address`：
  · 先吃掉该条目后面所有「续行」（6 空格以上缩进、不是 m_xxx:、不是列表项）；
  · 再写一行规范地址（含空格/非 ASCII 时用双引号 + \\uXXXX，与 Unity 写法一致）。

用法：
    python -B -X utf8 Tools/AbTileConvert/addressables_sync.py --check
    python -B -X utf8 Tools/AbTileConvert/addressables_sync.py --apply
"""
from __future__ import annotations

import argparse
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
GROUPS = REPO / "Assets/AddressableAssetsData/AssetGroups"
BS = chr(92)


def guid_map(roots):
    out = {}
    for root in roots:
        for meta in Path(root).rglob("*.meta"):
            m = re.search(r"^guid:\s*([0-9a-f]{32})", meta.read_text(encoding="utf-8", errors="ignore"), re.M)
            if m:
                asset = meta.with_name(meta.name[:-5])
                try:
                    asset = asset.resolve().relative_to(REPO.resolve())
                except ValueError:
                    pass
                out[m.group(1)] = asset.as_posix()
    return out


def fmt(addr):
    if all(32 < ord(c) < 127 for c in addr) and " " not in addr and '"' not in addr:
        return addr
    return '"' + "".join(c if 32 <= ord(c) < 127 else (BS + "u%04X" % ord(c)) for c in addr) + '"'


def is_continuation(line):
    return bool(re.match(r"^ {6,}", line)) and not line.lstrip().startswith(("m_", "-"))


def decode_escapes(value):
    """解开 YAML 双引号里的 \\uXXXX（Unity 对非 ASCII 地址就是这么写的）。"""
    out, i = [], 0
    while i < len(value):
        if value[i] == BS and i + 5 < len(value) and value[i + 1] == "u":
            try:
                out.append(chr(int(value[i + 2:i + 6], 16)))
                i += 6
                continue
            except ValueError:
                pass
        out.append(value[i])
        i += 1
    return "".join(out)


def current_address(block, k):
    """取当前 m_Address 的完整值：折行续行用空格接起来，再解开引号与转义。"""
    parts = [block[k].split("m_Address:", 1)[1].strip()]
    k2 = k + 1
    while k2 < len(block) and is_continuation(block[k2]):
        parts.append(block[k2].strip())
        k2 += 1
    value = " ".join(p for p in parts if p)
    if value.startswith('"'):
        value = value[1:]
        if value.endswith('"'):
            value = value[:-1]
        value = decode_escapes(value)
    return value


def sync(path, gmap, apply):
    lines = path.read_text(encoding="utf-8").splitlines()
    out, i, n, changed = [], 0, len(lines), 0
    while i < n:
        m = re.match(r"^  - m_GUID:\s*([0-9a-f]{32})\s*$", lines[i])
        if not m:
            out.append(lines[i])
            i += 1
            continue
        guid = m.group(1)
        j = i + 1
        while j < n and lines[j].startswith("    ") and not re.match(r"^  - ", lines[j]):
            j += 1
        block = lines[i:j]
        if guid not in gmap:
            out.extend(block)
            i = j
            continue
        expected = gmap[guid].rsplit(".", 1)[0]
        new_block, k = [block[0]], 1
        while k < len(block):
            if re.match(r"^    m_Address:", block[k]):
                new_block.append("    m_Address: " + fmt(expected))
                if current_address(block, k) != expected:
                    changed += 1
                k += 1
                while k < len(block) and is_continuation(block[k]):
                    k += 1
                continue
            new_block.append(block[k])
            k += 1
        keys = [l.strip().split(":")[0] for l in new_block[1:] if not l.lstrip().startswith("-")]
        if keys.count("m_Address") != 1 or "m_ReadOnly" not in keys:
            raise SystemExit(f"块结构异常 {path.name} {guid}: {keys}")
        out.extend(new_block)
        i = j
    if apply:
        path.write_text("\n".join(out) + "\n", encoding="utf-8")
    return changed


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--apply", action="store_true", help="写回；不带则只报告")
    ap.add_argument("--check", action="store_true", help="同默认：只报告不写")
    ap.add_argument("--root", action="append", default=None, help="默认 Assets/Bundles/CustomizationModel")
    args = ap.parse_args()
    roots = args.root or [REPO / "Assets/Bundles/CustomizationModel"]
    gmap = guid_map(roots)
    total = 0
    for f in sorted(GROUPS.glob("*.asset")):
        total += sync(f, gmap, args.apply)
    print(f"{'已重写' if args.apply else '地址与路径不一致（需重写）'}: {total} 条（映射 {len(gmap)} 个 GUID）")


if __name__ == "__main__":
    main()
