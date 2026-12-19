"""Append-only identity records. Commit registry/*.json along with the converter."""
from __future__ import annotations

import collections
import hashlib
import json
import os
import re
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent / "registry"
LIMIT = 128
VERSION = 1
# 转换流水线版本：只是"同一份源场景的转换结果会不会变"的标记，**不影响**模型身份（VERSION）。
# 改了材质/主题/切块等逻辑后 +1，theme_export 的缓存比对会自动失效并重转一次，
# 免得复用旧版本留下的坏结果（例如场景自带材质退化成 "?<pathID>"）。
PIPELINE = 3
ID = re.compile(r"[a-z0-9][a-z0-9_-]{0,47}")
FINGERPRINT = re.compile(r"(ground|high|decor|multi)_[0-9a-f]{12}")


def scope_key(scope):
    """Keep ordinary names readable, reserve room for shard letters, never blindly truncate."""
    raw = "_".join(scope)
    key = re.sub("[^a-z0-9_-]+", "_", raw.lower())
    if key != raw or len(key) > 42:
        token = hashlib.sha256(json.dumps(scope).encode()).hexdigest()[:12]
        key = key[:29] + "_" + token
    if not ID.fullmatch(key):
        raise ValueError(f"Invalid registry key: {key}")
    return key


def part_id(scope, part):
    base = scope_key(scope)
    if scope[0] == "scene":
        return base
    # a ... z, aa ... az, ba ...; even a one-part theme starts with _a.
    letters = ""
    while part:
        part, r = divmod(part - 1, 26)
        letters = chr(97 + r) + letters
    value = base + "_" + letters
    if not ID.fullmatch(value):
        raise ValueError(f"Invalid shard ID: {value}")
    return value


def _read(file, scope):
    if not file.exists():
        return {}
    data = json.loads(file.read_text(encoding="utf-8"))
    if data["version"] != VERSION or data["scope"] != list(scope) or data["limit"] != LIMIT:
        raise ValueError(f"Registry version, capacity or namespace conflict: {file}")
    entries = data["entries"]
    if not isinstance(entries, dict):
        raise ValueError(f"Invalid registry: {file}")
    return entries


def material_defaults(scope, root=None):
    """原名一旦分配就保留，避免缩减关卡集合后同名变体夺用旧 ID。"""
    file = (Path(root) if root is not None else ROOT) / (scope_key(scope) + ".json")
    if not file.exists():
        return {}
    defaults = json.loads(file.read_text(encoding="utf-8")).get("materialDefaults", {})
    if not isinstance(defaults, dict) or any(not re.fullmatch("[0-9a-f]{64}", v) for v in defaults.values()):
        raise ValueError(f"无效材质绑定：{file}")
    return defaults


def allocate(scope, fingerprints, root=None, *, defaults=None):
    """Return fingerprint -> (permanent ID, part). Absent entries retain both reservations."""
    scope = tuple(scope)
    if len(scope) not in (2, 3) or scope[0] != ("scene" if len(scope) == 2 else "theme"):
        raise ValueError(f"Invalid scope: {scope}")
    wanted = set(fingerprints)
    directory = Path(root) if root is not None else ROOT
    directory.mkdir(parents=True, exist_ok=True)
    file = directory / (scope_key(scope) + ".json")
    # Exclusive writer: a concurrent export must retry, not overwrite another allocation.
    lock = file.with_suffix(".lock")
    try:
        handle = lock.open("x")
    except FileExistsError as exc:
        raise RuntimeError(f"索引正被使用，确认没有导出进程后再清理残留锁 {lock}") from exc
    try:
        entries = _read(file, scope)
        previous = material_defaults(scope, directory)
        if defaults is None:
            defaults = previous
        if any(defaults.get(k) != v for k, v in previous.items()):
            raise ValueError(f"材质绑定已变化，请重新导出：{file}")
        counters = collections.Counter()
        totals = collections.Counter()
        ids = set()
        for key, record in entries.items():
            mid, part = record["id"], record["part"]
            match = FINGERPRINT.fullmatch(key)
            if (not match or not re.fullmatch(match[1] + r"_[0-9]{3,}", mid)
                    or mid in ids or not ID.fullmatch(mid) or type(part) is not int or part < 1):
                raise ValueError(f"Invalid or duplicate assignment in {file}: {key} -> {record}")
            ids.add(mid)
            counters[match[1]] = max(counters[match[1]], int(mid.split("_")[-1]))
            totals[part] += 1
            if scope[0] == "theme" and totals[part] > LIMIT:
                raise ValueError(f"Overfull part {part} in {file}")
        added = sorted(wanted.difference(entries))
        part = 1
        for key in added:
            match = FINGERPRINT.fullmatch(key)
            if not match:
                raise ValueError(f"Missing or invalid model fingerprint: {key}")
            kind = match[1]
            if scope[0] == "theme":
                while totals[part] >= LIMIT:
                    part += 1
            counters[kind] += 1
            totals[part] += 1
            entries[key] = dict(id=f"{kind}_{counters[kind]:03d}", part=part)
        if added or previous != defaults:
            data = dict(version=VERSION, limit=LIMIT, scope=scope, entries=entries)
            if defaults:
                data["materialDefaults"] = defaults
            with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=directory,
                                             delete=False, suffix=".tmp") as dest:
                json.dump(data, dest, ensure_ascii=False, indent=2)
                dest.write("\n")
            os.replace(dest.name, file)
        return {h: (entries[h]["id"], entries[h]["part"]) for h in wanted}
    finally:
        handle.close()
        lock.unlink()
