"""地块积木分类、归一化与去重指纹。存档 ID 由 skin_registry 分配。

分类不依赖 GameObject 名字（官方各关卡命名完全不同），只用几何 + 材质槽：
  · tile   ：XZ 单格（默认 0.60~1.32，与地图「四类换装」的范围一致）
    - ground：竖直厚度 ≤ HIGH_MIN_Y
    - high  ：竖直厚度 >  HIGH_MIN_Y（JT8-3 实测阈值 0.30）
  · multi  ：XZ 超过单格 → 归「自由摆放」，不进四类换装
  · decor  ：其余（贴花/装饰/背景等）
"""
from __future__ import annotations

import hashlib
import json
import numpy as np

TILE_MIN_XZ = 0.60
TILE_MAX_XZ = 1.32
HIGH_MIN_Y = 0.30
HIGH_HEIGHT = 0.40          # 与地图高台抬升量、JT8-3 导出一致
QUANT = 10000


def slice_block(block):
    """取一个积木块自己的顶点与子网格槽位。"""
    mesh = block["mesh"]
    tris_by_sub = [mesh["submeshes"][i]["triangles"] for i in block["sub_ids"]]
    if not any(len(t) for t in tris_by_sub):
        return None
    used, remap = np.unique(np.concatenate([t.ravel() for t in tris_by_sub if len(t)]), return_inverse=True)
    remap = remap.ravel()
    pos = mesh["pos"][used].astype(np.float64)
    normal = mesh["normal"][used].astype(np.float64) if mesh["normal"] is not None else None
    uv = mesh["uv"][used].astype(np.float64) if mesh["uv"] is not None else None
    if block["needs_world_matrix"]:
        m = block["world_matrix"]
        pos = pos @ m[:3, :3].T + m[:3, 3]
        if normal is not None:
            inv = np.linalg.inv(m[:3, :3]).T
            normal = normal @ inv.T
    if normal is not None:
        normal /= np.linalg.norm(normal, axis=1, keepdims=True).clip(min=1e-8)

    # 官方场景是 Z-up（XY 平面 + Z 高度），转成 Unity 的 Y-up：(x, y, z) -> (x, -z, y)
    pos = pos[:, [0, 2, 1]] * np.array([1.0, -1.0, 1.0])
    if normal is not None:
        normal = normal[:, [0, 2, 1]] * np.array([1.0, -1.0, 1.0])

    slots, start, mat_names = [], 0, [m.get("name") or f"mat{j}" for j, m in enumerate(block["materials"])]
    for j, part in enumerate(tris_by_sub):
        size = part.size
        slots.append(dict(slot=j, material=mat_names[j] if j < len(mat_names) else f"mat{j}",
                          indices=remap[start:start + size].tolist()))
        start += size
    return dict(positions=pos, normals=normal, uv=uv, slots=slots, tri_count=int(sum(len(t) for t in tris_by_sub)))


def bounds_of(part):
    p = part["positions"]
    lo, hi = p.min(0), p.max(0)
    return lo, hi, hi - lo


def classify(part, min_xz=TILE_MIN_XZ, max_xz=TILE_MAX_XZ, high_min_y=HIGH_MIN_Y):
    lo, hi, size = bounds_of(part)
    sx, sy, sz = float(size[0]), float(size[1]), float(size[2])
    if min_xz <= sx <= max_xz and min_xz <= sz <= max_xz:
        kind = "high" if sy > high_min_y else "ground"
    elif sx > max_xz or sz > max_xz:
        kind = "multi"
    else:
        kind = "decor"
    return dict(kind=kind, size=[round(sx, 4), round(sy, 4), round(sz, 4)],
                min_y=round(float(lo[1]), 4), max_y=round(float(hi[1]), 4),
                center=[round(float((lo[i] + hi[i]) / 2), 4) for i in range(3)])


def normalize(part, kind, height_high=HIGH_HEIGHT):
    """中心对齐 → 顶面 y=0 → XZ 归一到 1 格；高台额外缩放高度到 0.4。"""
    p = part["positions"].copy()
    n = part["normals"].copy() if part["normals"] is not None else None
    lo, hi, size = bounds_of(part)
    p[:, 0] -= (lo[0] + hi[0]) / 2
    p[:, 2] -= (lo[2] + hi[2]) / 2
    p[:, 1] -= hi[1]
    sx = 1.0 / max(size[0], 1e-6)
    sz = 1.0 / max(size[2], 1e-6)
    sy = (height_high / max(size[1], 1e-6)) if kind == "high" else 1.0
    p *= np.array([sx, sy, sz])
    if n is not None:
        n *= np.array([1.0 / sx, 1.0 / sy, 1.0 / sz])   # 轴对齐缩放：法线按逆缩放变换
        n /= np.linalg.norm(n, axis=1, keepdims=True).clip(min=1e-8)
    return p, n


def model_id(kind, positions, normals, uv, slots):
    """几何 + 槽位 的稳定指纹：量化解法忽略浮点抖动，保留 UV 接缝与绕序。"""
    key = np.round(np.column_stack([positions, normals if normals is not None else np.zeros_like(positions),
                                    uv if uv is not None else np.zeros((len(positions), 2))]) * QUANT).astype("<i4").tobytes()
    digest = hashlib.sha256(key + json.dumps(slots, sort_keys=True).encode()).hexdigest()
    return f"{kind}_{digest[:12]}"


def rebind_id(original, slots):
    """仅在主题合并替换了槽位名时使同一几何的不同材质版本各自占一个 ID。"""
    key = json.dumps([original, slots], sort_keys=True).encode()
    return original.split("_")[0] + "_" + hashlib.sha256(key).hexdigest()[:12]


def auto_high_threshold(thickness, default=HIGH_MIN_Y):
    """按命中家族的厚度做 1D 2-means，取两簇中点当 ground/high 分界。

    不同主题的地块厚度差别很大（肉鸽 0.15 / 0.45，a001 0.45 / 0.85），
    固定 0.30 会把整张 0.45 厚的地图全部判成高台；两簇分不开时回退默认值。
    """
    vals = sorted(float(v) for v in thickness if v > 0.01)
    if len(vals) < 6:
        return default
    lo, hi = vals[0], vals[-1]
    if hi - lo < 0.10:
        return default
    a, b = lo, hi
    for _ in range(30):
        mid = (a + b) / 2.0
        left = [v for v in vals if v <= mid]
        right = [v for v in vals if v > mid]
        if not left or not right:
            break
        a2, b2 = sum(left) / len(left), sum(right) / len(right)
        if abs(a2 - a) < 1e-4 and abs(b2 - b) < 1e-4:
            a, b = a2, b2
            break
        a, b = a2, b2
    if b - a < max(0.10, 0.15 * b):
        return default
    return round((a + b) / 2.0, 4)
