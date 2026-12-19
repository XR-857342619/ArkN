"""瓦片家族（tile family）识别。

实测结论（5 个关卡）：

| 关卡 | 瓦片家族 | 块数 | 说明 |
|---|---|---|---|
| level_main_08-17 | `S_playground_tiles01_final` / `S_playground_tiles02_final` / `S_playground_tiles_Qcity_row` | 81 | 同一家族里 ground 与 high 混在一起 |
| level_rogue6_5-1 | `S_playground_Low` / `S_playground_high` | 68 / 17 | 花海 |
| level_rogue6_1-1 | `S_playground_Low` / `S_playground_high` | 42 / 8 | 树海 |
| level_main_04-04 | `S_playground` / `S_playground_broken` | 90 / 2 | |
| level_main_10-05 | `S_playground_type` / `S_playground_high` | 28 / 9 | |
| level_main_00-01 | `S_Ground_tiles_Qcity` | 14 | 另有 `S_export_cube`(63) 疑似配套高台，需人工确认 |

所以：**家族靠名字 token 认（默认 `tiles|playground`），ground/high 靠几何判**，
并且工具要输出全部家族的评分供人工确认（允许用配置覆盖 token）。
"""
from __future__ import annotations

import collections
import re

DEFAULT_TOKEN = r"tiles|playground"


def family_key(name):
    """去掉结尾的序号，得到家族键。`S_playground_Low_2323` -> `S_playground_Low`。"""
    key = re.sub(r"[\d_]+$", "", name)
    return key or name


def is_lattice(x, tol=0.05):
    """官方瓦片中心落在半整数网格上（0.5 的整数倍）。"""
    return abs(x * 2 - round(x * 2)) < tol


def group(blocks):
    """blocks: [(block, part, classify_result)] -> {family: [条目]}"""
    out = collections.defaultdict(list)
    for b, part, c in blocks:
        out[family_key(b["name"])].append(dict(block=b, part=part, cls=c))
    return out


def score(items):
    """家族"像不像瓦片"的评分，用于报告排序（0~1）。"""
    n = len(items)
    if not n:
        return 0.0, dict(count=0)
    single = sum(1 for it in items if it["cls"]["kind"] in ("ground", "high"))
    aligned = sum(1 for it in items
                  if is_lattice(it["cls"]["center"][0]) and is_lattice(it["cls"]["center"][2]))
    shared_plane = 0
    tops = collections.Counter(round(it["cls"]["max_y"], 2) for it in items)
    bases = collections.Counter(round(it["cls"]["min_y"], 2) for it in items)
    if tops:
        shared_plane = max(tops.values()) / n
    parts = [single / n, aligned / n, shared_plane]
    return round(sum(parts) / len(parts), 3), dict(
        count=n, single_cell=single, aligned=aligned,
        shared_top=round(shared_plane, 3),
        top_planes=dict(tops.most_common(3)), base_planes=dict(bases.most_common(3)))


def match(fam, regex):
    return re.search(regex, fam, re.I) is not None


def planes(items, tol=0.02):
    """家族里单格块的顶面平面分布（按 0.01 取整后聚类）。"""
    import collections
    c = collections.Counter(round(it["cls"]["max_y"], 2) for it in items
                            if it["cls"]["kind"] in ("ground", "high"))
    return c


def suggest(fams, known_planes, known_bases=None, tol=0.03, min_blocks=2, min_share=0.8):
    """按「顶面落在已知甲板平面 + 网格对齐」补捞没被 token 命中的瓦片家族。

    实测例：level_main_04-04 的 `S_common_nopass`（2 块，顶面 -0.02，禁部署低地）
    名字里没有 tiles/playground，但顶面与主甲板完全一致。
    """
    out = []
    for fam, items in fams.items():
        single = [it for it in items if it["cls"]["kind"] in ("ground", "high")]
        if len(single) < min_blocks:
            continue
        on_plane = sum(1 for it in single
                       if any(abs(it["cls"]["max_y"] - p) <= tol for p in known_planes))
        aligned = sum(1 for it in single
                      if is_lattice(it["cls"]["center"][0]) and is_lattice(it["cls"]["center"][2]))
        share = on_plane / len(single)
        on_base = sum(1 for it in single
                      if known_bases and any(abs(it["cls"]["min_y"] - b) <= tol for b in known_bases))
        thin = all(abs(it["cls"]["max_y"] - it["cls"]["min_y"]) <= 0.05 for it in single)
        if share >= min_share and aligned / len(single) >= min_share and (on_base / len(single) >= min_share or thin):
            out.append(dict(family=fam, blocks=len(single), on_plane=round(share, 2),
                            on_base=round(on_base / len(single), 2), thin_plate=thin,
                            aligned=round(aligned / len(single), 2),
                            planes=dict(planes(single).most_common(3))))
    return out
