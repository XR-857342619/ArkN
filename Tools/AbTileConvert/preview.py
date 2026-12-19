"""切块预览：把 models/*.json + art.json + textures/*.png 渲成 PNG。

自己写的软件光栅化（numpy + Pillow），不依赖 Unity：
  · 正交投影，固定等距视角（可 --yaw / --pitch）；
  · 每像素 z-buffer；
  · 材质取 art.json 里的 `_MainTex`（可选叠 `_EmissionMap`），最近邻采样；
  · 光照 = 环境光 + 头灯方向的 Lambert，背面自动翻转法线，避免看到黑面。

用法：
    python -B -X utf8 Tools/AbTileConvert/preview.py Library/SkinAudit/abtile/level_rogue6_5-1
    python -B -X utf8 Tools/AbTileConvert/preview.py Library/SkinAudit/abtile/*     # 多个关卡各出一张
"""
from __future__ import annotations

import argparse
import glob
import json
import math
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

BG = (26, 28, 32)
AMBIENT = 0.42


def view_matrix(yaw_deg, pitch_deg):
    y, p = math.radians(yaw_deg), math.radians(pitch_deg)
    cy, sy, cp, sp = math.cos(y), math.sin(y), math.cos(p), math.sin(p)
    ry = np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]])
    rx = np.array([[1, 0, 0], [0, cp, -sp], [0, sp, cp]])
    return rx @ ry


def load_level(path):
    path = Path(path)
    models = [json.loads(Path(f).read_text(encoding="utf-8"))
              for f in sorted(glob.glob(str(path / "models/*.json")))]
    art = {a["name"]: a for a in json.loads((path / "art.json").read_text(encoding="utf-8"))}
    tex = {}
    for name, entry in art.items():
        for slot, t in entry["textures"].items():
            tex[(name, slot)] = np.asarray(
                Image.open(path / "textures" / t["file"]).convert("RGB"), dtype=np.float32) / 255.0
    return models, art, tex


def sample(tex_img, u, v):
    h, w, _ = tex_img.shape
    x = np.clip((u % 1.0) * (w - 1), 0, w - 1).astype(np.int32)
    y = np.clip((1.0 - (v % 1.0)) * (h - 1), 0, h - 1).astype(np.int32)
    return tex_img[y, x]


def render(model, art, tex, size=256, yaw=35.0, pitch=28.0):
    pos = np.array(model["positions"], dtype=np.float64)
    nrm = np.array(model["normals"], dtype=np.float64) if model.get("normals") else None
    uv = np.array(model["uv"], dtype=np.float64) if model.get("uv") else None
    rot = view_matrix(yaw, pitch)

    p = pos @ rot.T
    n = nrm @ rot.T if nrm is not None else None
    lo, hi = p.min(0), p.max(0)
    center = (lo + hi) / 2
    p[:, 0] -= center[0]
    p[:, 1] -= center[1]
    span = max(hi[0] - lo[0], hi[1] - lo[1], (hi[2] - lo[2]) * 0.5, 1e-6)
    scale = size * 0.82 / span
    sx = size / 2 + p[:, 0] * scale
    sy = size / 2 - p[:, 1] * scale
    depth = p[:, 2]

    img = np.zeros((size, size, 3), dtype=np.float32)
    img[:] = np.array(BG, dtype=np.float32) / 255.0
    zbuf = np.full((size, size), -1e9, dtype=np.float64)
    light = np.array([0.35, 0.55, 0.76])
    light /= np.linalg.norm(light)
    tris = 0

    for slot in model["slots"]:
        idx = np.array(slot["indices"], dtype=np.int64).reshape(-1, 3)
        mat = art.get(slot["material"], {})
        base = tex.get((slot["material"], "_MainTex"))
        emis = tex.get((slot["material"], "_EmissionMap"))
        for a, b, c in idx:
            tris += 1
            xs = np.array([sx[a], sx[b], sx[c]])
            ys = np.array([sy[a], sy[b], sy[c]])
            x0, x1 = int(max(np.floor(xs.min()), 0)), int(min(np.ceil(xs.max()), size - 1))
            y0, y1 = int(max(np.floor(ys.min()), 0)), int(min(np.ceil(ys.max()), size - 1))
            if x1 < x0 or y1 < y0:
                continue
            area = (xs[1] - xs[0]) * (ys[2] - ys[0]) - (xs[2] - xs[0]) * (ys[1] - ys[0])
            if abs(area) < 1e-12:
                continue
            gx, gy = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
            w0 = ((xs[1] - gx) * (ys[2] - gy) - (xs[2] - gx) * (ys[1] - gy)) / area
            w1 = ((xs[2] - gx) * (ys[0] - gy) - (xs[0] - gx) * (ys[2] - gy)) / area
            w2 = 1.0 - w0 - w1
            mask = (w0 >= -1e-6) & (w1 >= -1e-6) & (w2 >= -1e-6)
            if not mask.any():
                continue
            z = w0 * depth[a] + w1 * depth[b] + w2 * depth[c]
            sub = zbuf[y0:y1 + 1, x0:x1 + 1]
            mask &= z > sub
            if not mask.any():
                continue
            sub[mask] = z[mask]
            col = np.empty(mask.sum() + 0, dtype=np.float32)
            if n is not None:
                nn = (w0[mask, None] * n[a] + w1[mask, None] * n[b] + w2[mask, None] * n[c])
                nn /= np.linalg.norm(nn, axis=1, keepdims=True).clip(min=1e-9)
                lam = np.abs(nn @ light)
            else:
                lam = np.ones(mask.sum())
            shade = AMBIENT + (1.0 - AMBIENT) * lam
            rgb = np.ones((mask.sum(), 3), dtype=np.float32)
            if base is not None and uv is not None:
                uu = w0[mask] * uv[a, 0] + w1[mask] * uv[b, 0] + w2[mask] * uv[c, 0]
                vv = w0[mask] * uv[a, 1] + w1[mask] * uv[b, 1] + w2[mask] * uv[c, 1]
                rgb = sample(base, uu, vv)
                if emis is not None:
                    rgb = np.clip(rgb + sample(emis, uu, vv) * 0.6, 0, 1)
            img[y0:y1 + 1, x0:x1 + 1][mask] = rgb * shade[:, None]
    return Image.fromarray(np.clip(img * 255, 0, 255).astype(np.uint8), mode="RGB"), tris


def sheet(level_dir, size=256, cols=6, yaw=35.0, pitch=28.0):
    level_dir = Path(level_dir)
    (level_dir / "preview").mkdir(parents=True, exist_ok=True)
    models, art, tex = load_level(level_dir)
    models.sort(key=lambda m: (m["kind"], m["id"]))
    cells = []
    for m in models:
        img, tris = render(m, art, tex, size=size, yaw=yaw, pitch=pitch)
        cells.append((m, img, tris))
    rows = (len(cells) + cols - 1) // cols
    label_h = 26
    out = Image.new("RGB", (cols * size, rows * (size + label_h)), BG)
    d = ImageDraw.Draw(out)
    for i, (m, img, tris) in enumerate(cells):
        cx, cy = (i % cols) * size, (i // cols) * (size + label_h)
        out.paste(img, (cx, cy))
        d.text((cx + 4, cy + size + 5), f"{m['kind']}  {m['id'][-8:]}  tri={tris}", fill=(210, 214, 220))
        img.save(level_dir / "preview" / f"{m['kind']}_{m['id']}.png")
    out.save(level_dir / "preview" / "sheet.png")
    print(f"{level_dir.name}: {len(cells)} 个切块 -> {level_dir/'preview'/'sheet.png'}")
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("dirs", nargs="+", type=Path)
    ap.add_argument("--size", type=int, default=256)
    ap.add_argument("--cols", type=int, default=6)
    ap.add_argument("--yaw", type=float, default=35.0)
    ap.add_argument("--pitch", type=float, default=28.0)
    args = ap.parse_args()
    for d in args.dirs:
        for sub in sorted(Path().glob(str(d))):
            (sub / "preview").mkdir(parents=True, exist_ok=True)
            sheet(sub, size=args.size, cols=args.cols, yaw=args.yaw, pitch=args.pitch)


if __name__ == "__main__":
    main()
