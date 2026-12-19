"""场景 AB 解析：把 MeshRenderer 拆成「地块积木块」。

要点：
  · 顶点布局从 m_VertexData.m_Channels 读，不假设 stride 和各属性列号（实测有 stride 56/60 两套）；
  · 地形是静态合批的：Combined Mesh 顶点已在世界空间，用 m_StaticBatchInfo 的
    firstSubMesh/subMeshCount 把一段子网格切出来就是一个地块；
  · 非合批的 MeshRenderer 走自身的 Transform 世界矩阵。
"""
from __future__ import annotations

import numpy as np

CH_POSITION, CH_NORMAL, CH_TANGENT, CH_COLOR, CH_UV0, CH_UV1 = 0, 1, 2, 3, 4, 5


class SceneData:
    def __init__(self, env):
        self.env = env
        self.go_name = {}          # go pid -> name
        self.transform = {}        # go pid -> transform typetree
        self.renderers = []        # [{pid, go, materials, batch, externals, sf}]
        self.transform_go = {}     # Transform pid -> GameObject pid
        self.mesh_of_go = {}       # go pid -> mesh pid
        self.meshes = {}           # mesh pid -> (typetree, sf_key)
        self._world = {}
        self._mesh_cache = {}
        self._streams = {}

        readers = {}
        for o in env.objects:
            try:
                tree = o.read_typetree()
            except Exception:                                  # noqa: BLE001
                continue
            kind = o.type.name
            sf = o.assets_file
            if kind == "GameObject":
                self.go_name[o.path_id] = tree.get("m_Name", "")
            elif kind == "Transform":
                self.transform[tree["m_GameObject"]["m_PathID"]] = tree
                self.transform_go[o.path_id] = tree["m_GameObject"]["m_PathID"]
            elif kind == "MeshFilter":
                self.mesh_of_go[tree["m_GameObject"]["m_PathID"]] = tree["m_Mesh"]["m_PathID"]
            elif kind == "MeshRenderer":
                self.renderers.append(dict(
                    pid=o.path_id, go=tree["m_GameObject"]["m_PathID"], tree=tree,
                    cab=getattr(sf, "name", ""),
                    externals=[(e.path or "").split("/")[-1] for e in (getattr(sf, "externals", None) or [])]))
            elif kind == "Mesh":
                self.meshes[o.path_id] = tree
                readers[o.path_id] = o
        self.mesh_readers = readers

    def root_go(self, go, depth=0):
        """沿 m_Father 走到根节点，返回根 GameObject 的 pid。"""
        t = self.transform.get(go)
        if t is None or depth > 32:
            return go
        father = t.get("m_Father", {}).get("m_PathID", 0)
        father_go = self.transform_go.get(father)
        return self.root_go(father_go, depth + 1) if father_go else go

    # ---------- 变换 ----------
    def world_matrix(self, go, depth=0):
        if go in self._world:
            return self._world[go]
        t = self.transform.get(go)
        m = np.eye(4)
        if t is not None and depth < 64:
            p, q, s = t["m_LocalPosition"], t["m_LocalRotation"], t["m_LocalScale"]
            x, y, z, w = q["x"], q["y"], q["z"], q["w"]
            r = np.array([
                [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
            m[:3, :3] = r * np.array([s["x"], s["y"], s["z"]])
            m[:3, 3] = [p["x"], p["y"], p["z"]]
            father = t.get("m_Father", {}).get("m_PathID", 0)
            if father and self.transform.get(father) is not None:
                m = self.world_matrix(father, depth + 1) @ m
        self._world[go] = m
        return m

    # ---------- 流 ----------
    def _read_stream(self, stream):
        """m_StreamData → 从 bundle 内**对应的** .resS 读原始字节。

        注意：场景包可能有多个 serialized file、各自带 .resS，必须按 m_StreamData.path 的
        文件名精确匹配，否则会拿到别的流的字节（顶点数与长度对不上）。
        """
        path = (stream.get("path") or "").replace("\\", "/")
        want = path.rsplit("/", 1)[-1] if path else ""
        if want not in self._streams:
            data = b""
            for bf in self.env.files.values():
                files = getattr(bf, "files", {})
                reader = files.get(want) if want else None
                if reader is None:                       # 回退：任意一个 .resS
                    reader = next((r for n, r in files.items() if n.endswith(".resS")), None)
                if reader is not None:
                    data = bytes(getattr(reader, "bytes", b""))
                    break
            self._streams[want] = data
        data = self._streams[want]
        off = int(stream.get("offset") or 0)
        size = int(stream.get("size") or 0)
        if size <= 0:
            return b""
        return data[off:off + size]

    # ---------- 网格 ----------
    def mesh_arrays(self, mesh_pid):
        """返回 dict(pos, normal, uv, color, tris, submeshes)。

        顶点按 m_Channels 的 offset/dimension 自适应解码；索引按 m_IndexFormat 选 16/32 位。
        """
        if mesh_pid in self._mesh_cache:
            return self._mesh_cache[mesh_pid]
        m = self.meshes.get(mesh_pid)
        if m is None:
            self._mesh_cache[mesh_pid] = None
            return None
        vd = m["m_VertexData"]
        raw = bytes(vd["m_DataSize"])
        n = int(vd["m_VertexCount"])
        # 顶点在 .resS 流里（m_DataSize 为空）时，从 bundle 的 .resS 读
        stream = m.get("m_StreamData") or {}
        if (not raw) and int(stream.get("size") or 0) > 0:
            raw = self._read_stream(stream)
            if not raw:
                self._mesh_cache[mesh_pid] = None
                return None
        stride = (len(raw) // n) if n else 0
        channels = {i: c for i, c in enumerate(vd["m_Channels"]) if c.get("dimension", 0)}

        FORMAT_DTYPE = {0: "<f4", 1: "<f2", 2: np.uint8, 3: np.int8, 10: np.uint8, 11: np.int8}

        def column(ch, want, dtype=None):
            c = channels.get(ch)
            if c is None or stride == 0:
                return None
            dt = np.dtype(dtype or FORMAT_DTYPE.get(int(c.get("format", 0)), "<f4"))
            off = int(c["offset"])
            dim = int(c["dimension"])
            # 有些包的 m_Channels 维度是脏数据（见过 52），按 stride 兜底
            if dim > 8 or off + dim * dt.itemsize > stride:
                dim = next((d for d in (4, 3, 2, 1) if off + d * dt.itemsize <= stride), 0)
            if dim == 0:
                return None
            width = dim * dt.itemsize
            buf = np.frombuffer(raw, dtype=np.uint8).reshape(n, stride)[:, off:off + width]
            out = np.ascontiguousarray(buf).view(dt).reshape(n, dim)
            return out.astype(np.float32) if out.dtype != np.float32 else out

        pos = column(CH_POSITION, 3)
        if pos is None or stride == 0:
            self._mesh_cache[mesh_pid] = None
            return None
        normal = column(CH_NORMAL, 3)
        if normal is not None and normal.shape[1] < 3:
            normal = None
        elif normal is not None and normal.shape[1] > 3:
            normal = normal[:, :3]
        uv = column(CH_UV0, 2)
        if uv is not None and uv.shape[1] > 2:
            uv = uv[:, :2]
        color = column(CH_COLOR, 4)
        if color is not None and color.dtype != np.float32:
            color = color.astype(np.float32)

        ib = m["m_IndexBuffer"]
        ib = ib if isinstance(ib, (bytes, bytearray)) else bytes(ib)
        idt = np.dtype("<u2" if m.get("m_IndexFormat", 0) == 0 else "<u4")
        index = np.frombuffer(ib, dtype=idt) if len(ib) else np.zeros(0, dtype=idt)

        subs = []
        isz = idt.itemsize
        for sm in m["m_SubMeshes"]:
            first = int(sm.get("firstByte", 0)) // isz
            count = int(sm["indexCount"])
            part = index[first:first + count].astype(np.int64)
            base = int(sm.get("baseVertex", 0))
            if base:
                part = part + base
            part = part[part < n] if part.size else part
            subs.append(dict(first=first, count=count, base_vertex=base,
                             triangles=part[:len(part) - len(part) % 3].reshape(-1, 3)))
        out = dict(pos=pos, normal=normal, uv=uv, color=color, stride=stride,
                   channels=[(i, int(c["offset"]), int(c["dimension"])) for i, c in channels.items()],
                   submeshes=subs)
        self._mesh_cache[mesh_pid] = out
        return out

    # ---------- 地块积木 ----------
    def blocks(self):
        """逐个 MeshRenderer 产出一个地块积木块。"""
        for r in self.renderers:
            go = r["go"]
            mesh_pid = self.mesh_of_go.get(go)
            mesh = self.mesh_arrays(mesh_pid) if mesh_pid else None
            if mesh is None:
                continue
            batch = r["tree"].get("m_StaticBatchInfo") or {}
            count = int(batch.get("subMeshCount", 0))
            if count > 0:
                lo = int(batch.get("firstSubMesh", 0))
                sub_ids = list(range(lo, lo + count))
                world = False                     # 静态合批：顶点已在世界空间
            else:
                sub_ids = list(range(len(mesh["submeshes"])))
                world = True
            sub_ids = [i for i in sub_ids if i < len(mesh["submeshes"])]
            if not sub_ids:
                continue
            mats = []
            for ptr in r["tree"].get("m_Materials", []):
                fid = int(ptr.get("m_FileID", 0))
                cab = r["cab"] if fid == 0 else (
                    r["externals"][fid - 1] if 0 < fid <= len(r["externals"]) else None)
                mats.append(dict(file_id=fid, path_id=int(ptr.get("m_PathID", 0)), cab=cab))
            yield dict(go=go, name=self.go_name.get(go, ""), mesh_pid=mesh_pid, mesh=mesh,
                       sub_ids=sub_ids, materials=mats, static_batched=bool(count),
                       needs_world_matrix=world, world_matrix=self.world_matrix(go) if world else np.eye(4),
                       renderer=r["tree"], renderer_pid=r["pid"])
