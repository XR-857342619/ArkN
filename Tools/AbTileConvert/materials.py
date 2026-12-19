"""材质/贴图读取：CAB -> 文件 -> Material -> Texture2D。

方舟的地图材质库在 `arts/maps/<主题>/res.<hash>.ab`，材质属性就是 Unity Standard 家族，
`m_ValidKeywords` 直接给出 `_ALPHATEST_ON / _EMISSION / _METALLICGLOSSMAP / _NORMALMAP`。
"""
from __future__ import annotations

import numpy as np

import abio

# Unity TextureFormat 里会遇到的几种
TEXTURE_FORMATS = {10: "DXT1", 12: "DXT5", 24: "BC6H", 25: "BC7", 26: "BC4", 27: "BC5"}


class MaterialLibrary:
    """按 (CAB, pathID) 取材质；按 (CAB, pathID) 取贴图，必要时导出 PNG。"""

    def __init__(self, index):
        self.index = index          # cab -> [ab 路径]
        self._env = {}
        self._objects = {}
        self._added_externals = {}  # 追加登记（场景 AB 自身）的 serialized file 外部引用

    def add_env(self, env):
        """把已经加载的 env 登记进库（正在转换的场景 AB 自身）。

        地图场景里 MeshRenderer 的 m_Materials 常常指向**同包内**的 `<CAB>.sharedAssets`
        （如 MT_Qcity2 / MT_SecretRoom / MT_SecretRoom_common）：它们不在 `arts/maps` 索引里，
        `index.get(cab)` 查不到 provider，只能直接从这份 env 里取对象。
        """
        for bf in env.files.values():
            for name, sf in getattr(bf, "files", {}).items():
                self._added_externals[name] = [
                    (e.path or "").split("/")[-1] for e in (getattr(sf, "externals", None) or [])]
        for o in env.objects:
            try:
                cab = o.assets_file.name
            except Exception:                                  # noqa: BLE001
                continue
            self._objects.setdefault(cab, {})[(cab, o.path_id)] = o

    # ---------- 底层 ----------
    def _load(self, cab):
        if cab in self._env:
            return self._env[cab]
        paths = self.index.get(cab) or []
        path = abio.pick_provider(paths)
        if path is None:
            self._env[cab] = None
            return None
        env = abio.load(path)
        objects = {}
        for o in env.objects:
            try:
                objects[(o.assets_file.name, o.path_id)] = o
            except Exception:                                  # noqa: BLE001
                pass
        self._env[cab] = (path, env)
        self._objects[cab] = objects
        return self._env[cab]

    def _externals(self, cab):
        if cab in self._added_externals:            # 场景 AB 自身：add_env 已经记好了
            return self._added_externals[cab]
        loaded = self._load(cab)
        if loaded is None:                         # 索引里没有这个 cab（旧数据/已登记到 add_env）
            return []
        _path, env = loaded
        for _name, sf in list(env.files.values())[0].files.items():
            if _name == cab:
                return [(e.path or "").split("/")[-1] for e in (getattr(sf, "externals", None) or [])]
        return []

    def is_embedded(self, cab):
        return cab in self._added_externals

    def _object(self, cab, path_id):
        if not self.is_embedded(cab):
            self._load(cab)
        return (self._objects.get(cab) or {}).get((cab, path_id))

    # ---------- 材质 ----------
    def material(self, cab, path_id):
        o = self._object(cab, path_id)
        if o is None or o.type.name != "Material":
            return None
        tree = o.read_typetree()
        props = tree.get("m_SavedProperties", {})
        exts = self._externals(cab)
        shader_ptr = tree.get("m_Shader", {})
        shader = dict(cab=exts[shader_ptr["m_FileID"] - 1] if shader_ptr.get("m_FileID") else cab,
                      path_id=shader_ptr.get("m_PathID"))
        textures = {}
        for slot, env in props.get("m_TexEnvs", []):
            ptr = env.get("m_Texture", {})
            if not ptr.get("m_PathID"):
                continue
            files = ptr.get("m_FileID", 0)
            tcab = exts[files - 1] if 0 < files <= len(exts) else cab
            textures[slot] = dict(cab=tcab, path_id=ptr["m_PathID"],
                                  scale=[env["m_Scale"]["x"], env["m_Scale"]["y"]],
                                  offset=[env["m_Offset"]["x"], env["m_Offset"]["y"]])
        return dict(name=tree.get("m_Name", ""), cab=cab, path_id=path_id, shader=shader,
                    textures=textures,
                    floats={k: v for k, v in props.get("m_Floats", [])},
                    colors={k: [v["r"], v["g"], v["b"], v["a"]] for k, v in props.get("m_Colors", [])},
                    keywords=list(tree.get("m_ValidKeywords") or []))

    # ---------- 贴图 ----------
    def texture_info(self, cab, path_id):
        o = self._object(cab, path_id)
        if o is None or o.type.name != "Texture2D":
            return None
        t = o.read_typetree()
        return dict(name=t.get("m_Name", ""), cab=cab, path_id=path_id,
                    width=int(t.get("m_Width", 0)), height=int(t.get("m_Height", 0)),
                    format=TEXTURE_FORMATS.get(int(t.get("m_TextureFormat", 0)), str(t.get("m_TextureFormat"))))

    def texture_image(self, cab, path_id):
        """解码成 PIL Image（BC7/BC5/DXT 都走 UnityPy 的解码器）。"""
        o = self._object(cab, path_id)
        if o is None:
            return None
        return o.read().image

    def export_texture(self, cab, path_id, path, fix_normal=False):
        img = self.texture_image(cab, path_id)
        if img is None:
            return None
        if fix_normal:
            img = rebuild_normal_z(img)
        img.save(str(path))
        return path


def rebuild_normal_z(img):
    """BC5 法线是两通道（B 恒为 0），Unity Normal map 需要完整 RGB，重建 Z。

    Unity 的 Normal 贴图约定：z = sqrt(1 - x² - y²)，x/y 由 0..1 映射到 -1..1。
    """
    a = np.asarray(img.convert("RGB"), dtype=np.float32) / 255.0
    x = a[..., 0] * 2.0 - 1.0
    y = a[..., 1] * 2.0 - 1.0
    z = np.sqrt(np.clip(1.0 - x * x - y * y, 0.0, 1.0))
    out = np.empty_like(a)
    out[..., 0] = (x * 0.5 + 0.5)
    out[..., 1] = (y * 0.5 + 0.5)
    out[..., 2] = (z * 0.5 + 0.5)
    from PIL import Image
    return Image.fromarray(np.clip(out * 255.0 + 0.5, 0, 255).astype(np.uint8), mode="RGB")
