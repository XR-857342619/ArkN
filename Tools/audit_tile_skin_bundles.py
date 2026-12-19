"""Audit local, skin-only Addressables builds. Requires UnityPy. Never writes to the build."""
import argparse
import hashlib
import json
from collections import defaultdict
from pathlib import Path

import UnityPy


def measure(root):
    root = root.resolve()
    catalog = json.loads((root / "catalog.json").read_bytes())
    files = set()
    for key in catalog["m_InternalIds"]:
        if not key.endswith(".bundle"):
            continue
        base, sep, relative = key.replace("\\", "/").partition("}/")
        if not sep or not base.startswith("{"):
            raise ValueError(f"Expected a local runtime path, got {key}")
        file = (root / relative).resolve()
        file.relative_to(root)
        files.add(file)
    if not files:
        raise ValueError(f"No bundles in {root}")

    textures = defaultdict(list)
    for file in sorted(files):
        env = UnityPy.load(str(file))
        for obj in env.objects:
            if obj.type.name == "Texture2D":
                tex = obj.read()
                pixels = tex.get_image_data()
                if not pixels:
                    raise ValueError(f"Empty image data in {file} / {tex.m_Name}")
                textures[hashlib.sha256(pixels).digest()].append((tex.m_Name, file.name))
    if not textures:
        raise ValueError(f"No textures in {root}")
    size = sum(f.stat().st_size for f in files)
    copies = sum(map(len, textures.values()))
    print(f"{root.name}: {len(files)} bundles, {size} bytes ({size / 2**20:.3f} MiB), "
          f"{copies} Texture2D, {len(textures)} unique payloads")
    for hits in textures.values():
        if len(hits) > 1:
            print(f"  {len(hits)}x {hits[0][0]}  e.g. {hits[0][1]} / {hits[1][1]}")
    return size, set(textures), copies


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path, help="Directory containing catalog.json and platform subdirectory")
    parser.add_argument("--before", type=Path, help="Baseline for the same assets, platform and import settings")
    args = parser.parse_args()
    size, hashes, copies = measure(args.build)
    if args.before:
        old_size, old_hashes, _ = measure(args.before)
        print(f"Reduction: {1 - size / old_size:.2%}")
        if hashes != old_hashes:
            raise SystemExit(f"Payloads changed: missing={len(old_hashes - hashes)}, new={len(hashes - old_hashes)}")
    if copies != len(hashes):
        raise SystemExit(f"{copies - len(hashes)} duplicate Texture2D payloads")


if __name__ == "__main__":
    main()
