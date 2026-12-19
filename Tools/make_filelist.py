#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
make_filelist.py —— 生成 Assets/StreamingAssets/filelist.txt

用途：filelist.txt 只被 **安卓首启拷贝** 使用
（Init.cs 里 CopyOnFirstLaunch 包在 #if UNITY_ANDROID 里；
 桌面端 StreamingAssetsCopyUtility 检测到 hotfix 路径 == StreamingAssets 会直接跳过，连清单都不读）。

因此清单固定为「安卓需要的内容」：
  - 列出 StreamingAssets 下所有文件
  - **排除 arkfx/**（Windows 专用：D3D11 shader + DXT 贴图，安卓用不上，多拷 311MB）
  - **地图皮肤只收 `CustomizationModel/Android/`**：平铺在 `CustomizationModel/<packId>/` 的是
    Windows 端包（`pack.json.platform = StandaloneWindows64`），安卓读完也会因为平台不符被丢掉，
    白占首启拷贝体积；`PrepareAndroidAsync` 也只认 `CustomizationModel/Android/<packId>/` 这一层
  - 排除 filelist.txt 自身与 .meta

用法：
    python Tools/make_filelist.py
"""
import os

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
SA = os.path.join(ROOT, "Assets", "StreamingAssets")

# 只在 Windows 构建中使用的目录，安卓首启不需要
EXCLUDE_TOP_DIRS = {"arkfx"}

# 地图皮肤包根目录（与 CustomTileSkins.Folder 一致）与安卓专用子目录
SKIN_ROOT = "CustomizationModel"
SKIN_ANDROID = "Android"


def allowed(rel):
    """rel 为相对 StreamingAssets 的路径。地图皮肤只放行 <Android>/<packId>/<file>。"""
    parts = rel.split("/")
    if parts[0] in EXCLUDE_TOP_DIRS:
        return False
    if parts[0] == SKIN_ROOT:
        return len(parts) >= 4 and parts[1] == SKIN_ANDROID
    return True


def main():
    if not os.path.isdir(SA):
        print("找不到目录: " + SA)
        return 1

    out = []
    for dp, dns, fns in os.walk(SA):
        rel_dir = os.path.relpath(dp, SA).replace("\\", "/")
        parts = rel_dir.split("/") if rel_dir != "." else []
        if parts and parts[0] in EXCLUDE_TOP_DIRS:
            dns[:] = []
            continue
        if parts and parts[0] == SKIN_ROOT:
            if len(parts) == 1:                      # CustomizationModel/：只往下走 Android/
                dns[:] = [d for d in dns if d == SKIN_ANDROID]
            elif parts[1] != SKIN_ANDROID:           # Windows 平铺包，整棵跳过
                dns[:] = []
                continue
        for f in fns:
            if f == "filelist.txt" or f.endswith(".meta"):
                continue
            rel = (rel_dir + "/" + f) if rel_dir != "." else f
            rel = rel.replace("\\", "/")
            if allowed(rel):
                out.append(rel)
    out.sort()

    path = os.path.join(SA, "filelist.txt")
    with open(path, "w", encoding="utf-8") as fh:
        fh.write("\n".join(out) + "\n")

    print(f"写出 {path}")
    skin = [x for x in out if x.startswith(SKIN_ROOT + "/")]
    print(f"  共 {len(out)} 条，其中 arkfx_android="
          f"{sum(1 for x in out if x.startswith('arkfx_android/'))}"
          f"、地图皮肤(仅 Android)={len(skin)}"
          f"（已排除 arkfx/ 与 {SKIN_ROOT}/ 下的 Windows 皮肤包）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
