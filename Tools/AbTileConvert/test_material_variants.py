"""离线回归：同名材质、相同几何、不同来源以及缩减后重新合并。"""
import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import convert
import material_variants
import skin_registry as registry
import theme_export as export


class MaterialVariantsTest(unittest.TestCase):
    def setUp(self):
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
        stack.enter_context(patch.object(registry, "ROOT", self.root / "registry"))
        stack.enter_context(patch.object(export, "SCENE_OUT", self.root / "scenes"))

    def scene(self, name, embedded, png=b"same", glow=False):
        folder = export.SCENE_OUT / name
        (folder / "models").mkdir(parents=True)
        (folder / "textures").mkdir()
        (folder / "textures/t.png").write_bytes(png)
        art = dict(name="MT_Room", embedded=embedded, keywords=["_EMISSION"] if glow else [],
                   textures={"_MainTex": dict(file="t.png", cab=name, path_id=123)})
        model = dict(kind="high", hash="high_123456789abc", slots=[dict(material="MT_Room", indices=[0, 2, 1])],
                     positions=[[0,0,0],[1,0,0],[0,0,1]], normals=[[0,1,0]]*3, uv=[[0,0]]*3)
        report = dict(models=1, naming=dict(scene=name, group=dict(groupId="demo"), theme="room"))
        for file, data in [("art.json", [art]), ("report.json", report), ("models/high_001.json", model)]:
            (folder / file).write_text(json.dumps(data))
        return name, None

    def publish(self, *scenes):
        bucket = export.collect_theme_models("demo", scenes)["room"]
        group = dict(groupId="demo", short="Demo", slug="demo")
        [(_, path, _)] = export.write_pack(group, "room", bucket, self.root / "out")
        job = json.loads((path / "bake.json").read_bytes())
        bindings = {m["slots"][0]["material"]: m["id"] for m in job["models"]}
        self.assertEqual(len(bindings), len(job["models"]))
        self.assertEqual(bindings.keys(), {a["name"] for a in job["art"]})
        return bindings, job["art"], path

    def test_same_name_same_geometry_distinct_materials_stable_subset_and_restore(self):
        embedded = self.scene("a", True)
        external = self.scene("z", False, glow=True)
        mapping, art, _ = self.publish(embedded, external)
        self.assertEqual(len(mapping), 2)
        self.assertEqual({a["emission"] for a in art}, {True, False})
        self.assertEqual(len({a["mainTex"] for a in art}), 1)
        [local] = [a["name"] for a in art if not a["emission"]]
        self.assertTrue(local.startswith("MT_Room__v_"))
        self.assertEqual(self.publish(embedded)[0], {local: mapping[local]})
        self.assertEqual(self.publish(external, embedded)[0], mapping)

    def test_same_content_different_cab_deduplicates(self):
        result, art, _ = self.publish(self.scene("z", False), self.scene("a", True))
        self.assertEqual(result, {"MT_Room": "high_001"})
        self.assertEqual(len(art), 1)

    def test_different_png_never_overwrites_and_first_published_name_stays_bound(self):
        first = self.scene("a", True, b"first")
        before = self.publish(first)[0]
        after, art, path = self.publish(self.scene("b", False, b"second"), first, self.scene("c", True, b"third"))
        self.assertEqual(after["MT_Room"], before["MT_Room"])
        self.assertEqual(len(after), 3)
        self.assertEqual({(path / "textures" / a["mainTex"]).read_bytes() for a in art},
                         {b"first", b"second", b"third"})

    def test_single_scene_variants_get_independent_names_before_geometry_dedup(self):
        lib = Mock()
        lib.is_embedded.side_effect = lambda cab: cab != "external"
        lib.material.side_effect = lambda cab, pid: dict(name="MT_Room", shader={}, keywords=[],
                                                         floats={"_Mode": pid}, colors={}, textures={})
        block = dict(name="block", materials=[dict(cab="local", path_id=3), dict(cab="external", path_id=4)])
        part = dict(slots=[dict(slot=0), dict(slot=1)])
        aliases, art, _ = convert.export_art([(block, part, dict(kind="high"))], lib, self.root, "a")
        self.assertEqual(aliases["external", 4], "MT_Room")
        self.assertNotEqual(aliases["local", 3], "MT_Room")
        self.assertEqual(len(art), 2)

    def test_unresolved_used_material_aborts_before_registration(self):
        lib = Mock()
        lib.material.return_value = None
        block = dict(name="block", materials=[dict(cab="local", path_id=3)])
        with self.assertRaisesRegex(ValueError, "block.*local"):
            convert.export_art([(block, dict(slots=[{}]), dict(kind="high"))], lib, self.root, "a")
        self.assertFalse(registry.ROOT.exists())
        self.assertFalse((self.root / "art.json").exists())
        block["materials"][0]["path_id"] = 0
        with self.assertRaisesRegex(ValueError, "槽 0"):
            list(convert.slot_refs(block, dict(slots=[{}])))

    def test_missing_png_duplicate_and_placeholder_invalidate_cache(self):
        self.scene("a", False)
        folder = export.SCENE_OUT / "a"
        self.assertTrue(export.materials_complete(folder))
        file = folder / "art.json"
        data = json.loads(file.read_bytes())
        for invalid in [data * 2, data + [dict(name="?3")]]:
            file.write_text(json.dumps(invalid))
            self.assertFalse(export.materials_complete(folder))
        file.write_text(json.dumps(data))
        (folder / "textures/t.png").unlink()
        self.assertFalse(export.materials_complete(folder))

    def test_keyword_order_and_texture_transform(self):
        path = self.root / "t.png"
        path.write_bytes(b"image")
        files = {"_MainTex": path}
        a = dict(name="M", keywords=["a", "b"], textures={"_MainTex": {}})
        b = dict(a, keywords=["b", "a"])
        c = dict(a, textures={"_MainTex": {"scale": [2, 2]}})
        names, _, _, _ = material_variants.resolve(("scene", "a"), {1: (a, files), 2: (b, files), 3: (c, files)})
        self.assertEqual(names[1], names[2])
        self.assertNotEqual(names[1], names[3])


if __name__ == "__main__":
    unittest.main()
