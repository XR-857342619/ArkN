"""Offline regression tests. No client files, Unity or installed packs required."""
import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

import numpy as np

import bake
import convert
import emit_bake
import naming
import skin_registry as registry
import theme_export
import tiles


def read(file):
    return json.loads(file.read_text(encoding="utf-8"))


def fingerprint(n):
    return f"high_{n:012x}"


class RegistryTests(unittest.TestCase):
    scope = ("theme", "act14side", "kjerag")

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        for obj, field, value in [(registry, "ROOT", self.root / "registry"),
                                  (theme_export, "SCENE_OUT", self.root / "scenes"),
                                  (theme_export, "THEME_OUT", self.root / "packs")]:
            context = patch.object(obj, field, value)
            context.start()
            self.addCleanup(context.stop)

    def test_append_remove_restore_and_reshuffle(self):
        orig = [fingerprint(i) for i in range(100, 228)]
        old = registry.allocate(self.scope, orig)
        new = registry.allocate(self.scope, list(reversed(orig)) + [fingerprint(0)])
        self.assertEqual(old, {h: new[h] for h in old})
        self.assertEqual(new[fingerprint(0)], ("high_129", 2))
        partial = registry.allocate(self.scope, [fingerprint(0), fingerprint(1)])
        self.assertEqual(partial[fingerprint(1)], ("high_130", 2))
        self.assertEqual(old, registry.allocate(self.scope, orig))
        self.assertEqual(registry.part_id(self.scope, 1), "theme_act14side_kjerag_a")
        self.assertEqual(registry.part_id(self.scope, 27), "theme_act14side_kjerag_aa")

    def test_long_names_and_scope_conflicts(self):
        pids = {registry.part_id(("theme", "a" * 70, t), p) for t in ("foo", "bar") for p in (1, 2)}
        self.assertEqual(len(pids), 4)
        self.assertTrue(all(registry.ID.fullmatch(pid) for pid in pids))
        registry.allocate(("theme", "a_b", "c"), [fingerprint(1)])
        with self.assertRaises(ValueError):
            registry.allocate(("theme", "a", "b_c"), [fingerprint(2)])

    def test_duplicate_id_fails_closed(self):
        registry.allocate(self.scope, [fingerprint(0), fingerprint(1)])
        file = next(registry.ROOT.glob("*.json"))
        data = read(file)
        data["entries"][fingerprint(1)]["id"] = "high_001"
        file.write_text(json.dumps(data), encoding="utf-8")
        with self.assertRaises(ValueError):
            registry.allocate(self.scope, [fingerprint(2)])

    def test_geometry_uv_and_material_slot_are_part_of_key(self):
        pos = np.eye(3)
        uv = np.zeros((3, 2))
        slots = [{"indices": [0, 1, 2], "slot": 0, "material": "A"}]
        def key(p=pos, u=uv, s=slots):
            return tiles.model_id("ground", p, pos, u, s)
        self.assertEqual(key(), key(p=pos+1e-7))
        self.assertEqual(len({key(), key(p=pos+.02), key(u=uv+.1),
                              key(s=[dict(slots[0], material="B")]),
                              key(s=[dict(slots[0], indices=[2, 1, 0])])}), 5)

    def test_scene_and_batch_are_independent(self):
        def assign(scene, hashes):
            models = [dict(id=h) for h in hashes]
            instances = [dict(model=h) for h in hashes]
            pid = convert.assign_scene(models, instances, scene, "kjerag", naming.Namer({}, []))
            self.assertEqual([m["id"] for m in models], [i["model"] for i in instances])
            return pid, {m["hash"]: m["id"] for m in models}
        a, b = "level_act14side_01", "level_act14side_04"
        one, other = fingerprint(8), fingerprint(1)
        first = assign(a, [one])
        again = assign(a, [other, one])
        self.assertEqual(first[1][one], again[1][one])
        self.assertEqual(len({first[0], assign(b, [one])[0], registry.part_id(self.scope, 1)}), 3)

    def test_cross_scene_union_rebuild_and_split(self):
        def scene(name, numbers, theme):
            folder = theme_export.SCENE_OUT / name
            (folder / "models").mkdir(parents=True)
            report = dict(models=len(numbers), naming=dict(scene=name, group=dict(groupId="act14side"),
                                                          theme=theme, themeCn=None))
            (folder / "report.json").write_text(json.dumps(report))
            (folder / "art.json").write_text('[{"name":"A","textures":{}}]')
            for n in numbers:
                m = dict(kind="high", hash=fingerprint(n), positions=[[0,0,0],[1,0,0],[0,0,1]],
                         normals=[[0,1,0]]*3, uv=[[0,0],[1,0],[0,1]],
                         slots=[dict(material="A", indices=[0,2,1])])
                (folder / "models" / f"x{n}.json").write_text(json.dumps(m))
            return (name, None)

        def publish(scenes):
            with patch.object(theme_export, "scenes_of_group", return_value=scenes), \
                    contextlib.redirect_stdout(io.StringIO()):
                packs = theme_export.export_group("act14side", do_bake=False, log=lambda *_: None)
            labels, refs = [], {}
            for pid, path in packs:
                job = read(path / "bake.json")
                self.assertEqual(job["packId"], pid)
                self.assertLessEqual(len(job["models"]), 128)
                for m in job["models"]:
                    labels.append(m["displayName"])
                    h = read(path / "models" / (m["id"] + ".json"))["hash"]
                    refs[(pid, m["id"])] = h
            self.assertEqual(len(labels), len(set(labels)))
            self.assertEqual(len(labels), len(refs))
            return refs

        a = scene("a", range(1, 70), "kjerag")
        b = scene("b", range(50, 129), "kjerag")
        c = scene("c", [0], "kjerag")
        d = scene("d", [1], "other")
        old = publish([a, b])
        self.assertEqual(len(old), 128)
        new = publish([d, c, b, a])
        self.assertEqual(len(new), 130)
        self.assertEqual(old, {ref: new[ref] for ref in old})
        self.assertEqual(new[("theme_act14side_kjerag_b", "high_129")], fingerprint(0))
        self.assertEqual(old, publish([b, a]))
        self.assertEqual(new, publish([a, b, c, d]))

    def test_registry_is_reproducible_and_immutable_on_rebuild(self):
        active = [fingerprint(8), "ground_123456abcdef", fingerprint(3)]
        a = registry.allocate(self.scope, active)
        file = next(registry.ROOT.glob("*.json"))
        before = file.read_bytes()
        self.assertEqual(a, registry.allocate(self.scope, active[::-1]))
        self.assertEqual(before, file.read_bytes())
        self.assertEqual(a, registry.allocate(self.scope, active[::-1], root=self.root / "fresh"))
        with self.assertRaises(ValueError):
            registry.allocate(self.scope, ["high_013"])
        self.assertEqual(before, file.read_bytes())

    def test_failed_scene_or_busy_registry_cannot_be_silently_published(self):
        scope = self.scope
        registry.ROOT.mkdir(parents=True)
        lock = registry.ROOT / (registry.scope_key(scope) + ".lock")
        lock.touch()
        with self.assertRaises(RuntimeError):
            registry.allocate(scope, [fingerprint(8)])
        self.assertTrue(lock.exists())
        with patch.object(theme_export, "scenes_of_group", return_value=[("missing", None)]), \
                self.assertRaises(FileNotFoundError):
            theme_export.export_group("act14side", do_bake=False, log=lambda *_: None)

    def test_no_pack_id_override(self):
        job = dict(packId="scene_demo")
        (self.root / "bake.json").write_text(json.dumps(job))
        (self.root / "report.json").write_text(json.dumps(dict(naming=job)))
        with self.assertRaises(ValueError):
            emit_bake.emit(self.root, "theme_demo_a")
        with patch.object(sys, "argv", ["bake.py", str(self.root), "--pack-id", "wrong"]), \
                self.assertRaises(SystemExit), patch.object(bake, "stage", side_effect=AssertionError):
            bake.main()


if __name__ == "__main__":
    unittest.main()
