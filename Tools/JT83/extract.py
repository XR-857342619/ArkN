"""JT8-3 static batch extraction. The scene is read only, using zhou_pipeline's akio."""
import hashlib
import json
import zipfile

import numpy as np

ENTRY = "scenes/obt/main/level_main_08-17/level_main_08-17.ab"
CAB = "CAB-ea735b7bac77bb00f04e435432ce8496"
MATERIALS = {-1496250207163833350: "MT_Bridge", -3075933334375489612: "MT_Bridge_Common"}


def floats(a):
    return a.round(6).ravel().tolist()


def isolate(mesh, batch, refs):
    raw, count, triangles, groups, stride, layout, _ = mesh
    if stride != 56 or layout != [(0, 3, 0), (12, 3, 0), (24, 4, 0), (40, 2, 0), (48, 2, 0)]:
        raise ValueError(f"Unknown JT8-3 vertex layout {stride}, {layout}")
    parts = [triangles[groups == index] for index in batch]
    used, remap = np.unique(np.concatenate(parts).ravel(), return_inverse=True)
    remap = remap.ravel()
    a = np.ndarray((count, 14), "<f4", buffer=raw)[used].astype(float)
    if not np.isfinite(a).all():
        raise ValueError("Non-finite vertex")
    # Static batching already baked the transforms. Native -Z becomes Unity +Y.
    p, n = a[:, [0, 2, 1]], a[:, [3, 5, 4]]
    p[:, 1] *= -1
    n[:, 1] *= -1
    span = np.ptp(p, axis=0)
    if min(span) < .01 or max(span) > 1.2:
        raise ValueError(f"Unexpected bounds {span}")
    kind = "high" if span[1] > .30 else "ground"
    scale = np.array([1 / span[0], .4 / span[1] if kind == "high" else 1, 1 / span[2]])
    p -= (p.min(0) + p.max(0)) / 2
    p[:, 1] -= p[:, 1].max()
    p *= scale
    n /= scale
    n /= np.linalg.norm(n, axis=1, keepdims=True).clip(min=1e-8)
    slots = []
    start = 0
    for ref, part in zip(refs, parts):
        end = start + part.size
        slots.append(dict(material=MATERIALS[ref], triangles=remap[start:end].tolist()))
        start = end
    # Ignore small translation errors, retain UV seams, winding and material splits.
    key = np.round(np.column_stack((p, n, a[:, 10:12])) * 10000).astype("<i4").tobytes()
    digest = hashlib.sha256(key + json.dumps(slots, sort_keys=True).encode()).hexdigest()
    return dict(id=kind + "_" + digest[:12], positions=floats(p), normals=floats(n),
                uv=floats(a[:, 10:12]), slots=slots)


def extract(akio, path):
    if zipfile.is_zipfile(path):
        with zipfile.ZipFile(path) as archive:
            blob = archive.read(ENTRY)
    else:
        blob = path.read_bytes()
    s = akio.Scene(blob)
    meshes = {akio.ref(t["m_GameObject"], k): akio.ref(t["m_Mesh"], k)
              for k, t in s.tt.items() if s.kind[k] == "MeshFilter"}
    cache, models, rows = {}, {}, []
    for k, t in s.tt.items():
        if s.kind[k] != "MeshRenderer":
            continue
        go = akio.ref(t["m_GameObject"], k)
        name = s.go_name[go]
        if not name.startswith("S_playground_tiles"):
            continue
        m = meshes[go]
        if m not in cache:
            cache[m] = akio.mesh_triangles(s, m)
        b = t["m_StaticBatchInfo"]
        begin = b["firstSubMesh"]
        batch = range(begin, begin + b["subMeshCount"])
        refs = []
        for ptr in t["m_Materials"]:
            file_id = ptr["m_FileID"]
            if file_id < 1 or not s.reader(k).assets_file.externals[file_id - 1].path.endswith(CAB):
                raise ValueError(f"Unexpected material file on {name}")
            refs.append(ptr["m_PathID"])
        if not batch or len(batch) != len(refs):
            raise ValueError(f"Missing slots on {name}")
        model = isolate(cache[m], batch, refs)
        for j, slot in zip(batch, model["slots"]):
            sub = s.tt[m]["m_SubMeshes"][j]
            if sub.get("baseVertex", 0) or not slot["triangles"] or sub["indexCount"] != len(slot["triangles"]):
                raise ValueError(f"Invalid submesh {j} on {name}")
        models.setdefault(model["id"], model)
        rows.append(dict(source=name, skin="custom/jt83/" + model["id"], firstSubMesh=begin,
                         pathIds=list(map(str, refs)), slots=[MATERIALS[i] for i in refs],
                         triangles=sum(len(slot["triangles"]) // 3 for slot in model["slots"])))
    if len(rows) != 81 or sum(len(r["slots"]) for r in rows) != 91:
        raise ValueError("Expected JT8-3 with 81 tile renderers and 91 slots")
    index = dict(sceneSha256=hashlib.sha256(blob).hexdigest(), materialCab=CAB,
                 instances=sorted(rows, key=lambda r: r["source"]))
    return [models[k] for k in sorted(models)], index
