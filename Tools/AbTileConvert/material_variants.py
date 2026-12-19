"""在模型去重之前按实际材质内容分配稳定名称。场景和主题各自保留原名绑定。"""
from __future__ import annotations

import hashlib
import json
import re

import skin_registry


def signature(entry, files):
    # 排除场景、临时文件名和贴图 PPtr。不同 CAB 中相同的 PNG 和属性可以复用。
    textures = {}
    for slot, tex in entry.get("textures", {}).items():
        path = files[slot]
        if not path.is_file() or path.stat().st_size == 0:
            raise ValueError(f"{entry['name']} / {slot} 缺少贴图 {path}")
        textures[slot] = dict(sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                              scale=tex.get("scale", [1, 1]), offset=tex.get("offset", [0, 0]))
    data = dict(shader=entry.get("shader"), keywords=sorted(entry.get("keywords") or []),
                floats=entry.get("floats", {}), colors=entry.get("colors", {}), textures=textures)
    token = hashlib.sha256(json.dumps(data, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
    return token, {slot: t["sha256"] for slot, t in textures.items()}


def resolve(scope, sources):
    """sources 的键为场景中的 PPtr 或 (场景名, 材质名)，值为 (art 条目, 槽位到 PNG 的映射)。"""
    defaults = skin_registry.material_defaults(scope)
    variants, keys = {}, {}
    for key, (entry, files) in sources.items():
        name = entry.get("sourceName", entry["name"])
        if not name or re.search(r'[<>:"/\\|?*\x00-\x1f]', name) or name.endswith((" ", ".")):
            raise ValueError(f"材质名不适合作为文件名：{name!r}")
        token, pngs = signature(entry, files)
        keys[key] = name, token
        # 首次导出优先让外部库保留原名。旧缓存缺来源时优先纹理槽完整的一版。
        order = (bool(entry.get("embedded")), -len(files), token)
        group = variants.setdefault(name, {})
        if token not in group or order < group[token][0]:
            group[token] = order, entry, files, pngs

    aliases, art, textures = {}, {}, {}
    used_names, used_paths = set(), set()
    for name, group in sorted(variants.items()):
        primary = defaults.setdefault(name, min(group, key=lambda t: group[t][0]))
        shared = {}
        for token in sorted(group, key=lambda t: (t != primary, t)):
            _, entry, files, pngs = group[token]
            alias = name if token == primary else f"{name}__v_{token[:16]}"
            if alias.casefold() in used_names:
                raise ValueError(f"材质名冲突：{alias}")
            used_names.add(alias.casefold())
            aliases[name, token] = alias
            item = dict(entry, name=alias, sourceName=name, textures={})
            for slot, tex in entry.get("textures", {}).items():
                if not re.fullmatch(r"[A-Za-z0-9_]+", slot):
                    raise ValueError(f"{name} 的贴图槽名无效：{slot!r}")
                # 同一原名、相同槽位、相同 PNG 只打包一次。不同用途不能混用导入设置。
                key = slot, pngs[slot]
                if key in shared:
                    item["textures"][slot] = dict(tex, file=shared[key])
                    continue
                filename = f"{alias}__{slot.strip('_')}.png"
                shared[key] = filename
                if filename.casefold() in used_paths:
                    raise ValueError(f"贴图文件名冲突：{filename}")
                used_paths.add(filename.casefold())
                item["textures"][slot] = dict(tex, file=filename)
                textures[filename] = files[slot]
            art[alias] = item
    return {key: aliases[pair] for key, pair in keys.items()}, art, textures, defaults
