"""Windows 安装器的安全回归。所有安装都使用独立临时目录。"""
import argparse
import contextlib
import hashlib
import io
import json
import os
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

import install_pack as ip
import skin_registry
import theme_export


BASE = "theme_demo_sea"
A, B, C = [BASE + "_" + suffix for suffix in ("a", "b", "aa")]


class InstallerTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name).resolve()
        self.target = ip.project_target(self.folder)
        self.output = io.StringIO()
        capture = contextlib.redirect_stdout(self.output)
        capture.__enter__()
        self.addCleanup(capture.__exit__, None, None, None)

    def package(self, pid, data=b"data", extra=None, **fields):
        path = self.folder / (pid + ".zip")
        m = dict(version=1, platform=ip.PLATFORM, unity=ip.UNITY, packId=pid, ids=["high_001"],
                 sha256=hashlib.sha256(data).hexdigest())
        m.update(fields)
        with zipfile.ZipFile(path, "w") as z:
            z.writestr(pid + "/pack.json", json.dumps(m))
            z.writestr(pid + "/" + ip.BUNDLE_FMT.format(pid), data)
            if extra:
                z.writestr(extra, b"extra")
        return path

    def add(self, pid, **fields):
        path = self.package(pid, **fields)
        self.assertEqual(ip.install(path, self.target)[0], "ok")
        return path

    def remove(self, pid, dry=False):
        return ip.do_uninstall(argparse.Namespace(uninstall=pid, force=True, dry_run=dry), self.target)

    def batch(self, *paths, force=False, dry=False, prune=True):
        args = argparse.Namespace(zips=list(paths), dir=[], force=force, prune=prune, dry_run=dry)
        return ip.do_install(args, self.target)

    def snapshot(self):
        return {p.relative_to(self.target): p.read_bytes() if p.is_file() else None
                for p in self.target.rglob("*")}

    def test_only_streaming_root_and_real_project_install(self):
        import bake
        legacy = self.folder / "CustomizationModel"
        path = self.package(A)
        self.assertEqual(ip.install(path, legacy, force=True)[0], "fail")
        self.assertFalse(legacy.exists())
        with patch.object(bake, "REPO", self.folder):
            bake.install_to_project(path)
            bake.install_to_project(path)
            self.assertFalse((self.folder / ip.BACKUPS).exists())
            bake.install_to_project(self.package(A, b"replacement"))
        self.assertTrue(list((self.folder / ip.BACKUPS).glob(f"*/old/{A}/pack.json")))
        self.assertFalse((self.target / ip.BACKUPS).exists())
        self.assertEqual(ip.verify_installed(self.target), (1, 0))

    def test_default_project_and_player_discovery(self):
        player = self.folder / "Demo_Data" / "StreamingAssets"
        player.mkdir(parents=True)
        (self.folder / "Demo.exe").touch()
        with patch.object(ip, "__file__", str(self.folder / "install_pack.py")):
            self.assertEqual(ip.default_target(), player / "CustomizationModel")
            (self.folder / "Assets").mkdir()
            (self.folder / "ProjectSettings").mkdir()
            (self.folder / "ProjectSettings/ProjectVersion.txt").touch()
            self.assertEqual(ip.default_target(), self.target)

    def test_uninstall_boundary_and_dry_run(self):
        self.add(A)
        before = self.snapshot()
        for pid in ("", ".", "..", "../Custom/" + A, str(self.target / A), "C:\\", "con", "nul",
                    "com1", "lpt2", A.upper(), A + ".", A + "\\", A + ":ads", A + " "):
            self.assertEqual(self.remove(pid), 1, pid)
        self.assertEqual(self.remove(A, True), 0)
        self.assertEqual(self.snapshot(), before)
        self.assertEqual(self.remove(A), 0)
        self.assertFalse((self.target / A).exists())
        self.assertEqual(ip.installed(self.target), [])
        self.assertEqual(len(list(self.folder.glob(f"{ip.BACKUPS}/*/old/{A}/pack.json"))), 1)

    def test_dry_run_no_action_never_enters_menu(self):
        with patch.object(sys, "argv", ["installer", "--dry-run"]), patch.object(ip, "menu") as menu, \
                contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            ip.main()
        menu.assert_not_called()

    def test_force_does_not_take_over_other_content(self):
        path = self.package(A)
        dest = self.target / A
        dest.mkdir(parents=True)
        sentinel = dest / "user.obj"
        sentinel.write_bytes(b"user")
        for case in ("obj", "mixed", "different-id", "corrupt"):
            if case == "mixed":
                with zipfile.ZipFile(path) as z:
                    z.extractall(self.target)
            elif case == "different-id":
                sentinel.unlink()
                manifest = dest / "pack.json"
                m = json.loads(manifest.read_bytes())
                m["packId"] = B
                manifest.write_text(json.dumps(m))
            elif case == "corrupt":
                m["packId"] = A
                manifest.write_text(json.dumps(m))
                (dest / ip.BUNDLE_FMT.format(A)).write_bytes(b"changed")
            before = self.snapshot()
            self.assertEqual(ip.install(path, self.target, True)[0], "fail", case)
            self.assertEqual(self.remove(A), 1, case)
            self.assertEqual(self.snapshot(), before)

    def test_force_preserves_tmp_and_unity_meta_and_backup(self):
        self.add(A)
        sentinel = self.target / (A + ".tmp") / "user.txt"
        sentinel.parent.mkdir()
        sentinel.write_bytes(b"keep")
        meta = self.target / A / "pack.json.meta"
        meta.write_bytes(b"guid")
        path = self.package(A, b"new")
        self.assertEqual(ip.install(path, self.target, True)[0], "ok")
        self.assertEqual(sentinel.read_bytes(), b"keep")
        self.assertEqual(meta.read_bytes(), b"guid")
        old = next(self.folder.glob(f"{ip.BACKUPS}/*/old/{A}"))
        self.assertEqual((old / ip.BUNDLE_FMT.format(A)).read_bytes(), b"data")
        self.assertEqual(ip.verify_installed(self.target), (1, 0))

    def test_malformed_archives_abort_entire_batch(self):
        good = self.package(A)
        for fields in (dict(extra=B + "/notes"), dict(extra="../user"), dict(packId=A),
                       dict(sha256=None), dict(sha256="0" * 64), dict(unity="0"), dict(ids=["x", "x"])):
            self.assertEqual(self.batch(good, self.package(B, **fields), force=True), 1)
            self.assertFalse(self.target.exists())
        self.assertEqual(self.batch(good, force=True, dry=True), 0)
        self.assertFalse(self.target.exists())

    def test_failed_second_replace_rolls_back_entire_batch(self):
        self.add(A)
        self.add(B)
        a, b = self.package(A, b"aaa"), self.package(B, b"bbb")
        original = ip.move_folder

        def fail(src, dst):
            if src.parent.name == "stage" and dst == self.target / B:
                raise PermissionError("simulated")
            original(src, dst)

        with patch.object(ip, "move_folder", side_effect=fail):
            self.assertEqual(self.batch(a, b, force=True), 1)
        for pid in (A, B):
            self.assertEqual((self.target / pid / ip.BUNDLE_FMT.format(pid)).read_bytes(), b"data")
        self.assertIn("已回滚", self.output.getvalue())
        self.assertEqual(ip.verify_installed(self.target), (2, 0))

    def test_linked_root_pack_and_backup_rejected(self):
        self.add(A)
        outside = self.folder / "outside"
        outside.mkdir()
        (self.target / A).rename(outside / A)
        for link, source in [(self.target / A, outside / A), (self.folder / "link", outside),
                             (self.folder / ip.BACKUPS, outside)]:
            if os.name == "nt":
                subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
                                "New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_SOURCE | Out-Null"],
                               check=True, env=dict(os.environ, TEST_LINK=str(link), TEST_SOURCE=str(source)))
            else:
                link.symlink_to(source, target_is_directory=True)
        self.assertEqual(self.remove(A), 1)
        self.assertEqual(ip.install(self.package(B), ip.project_target(self.folder / "link"), True)[0], "fail")
        self.assertEqual(ip.install(self.package(B), self.target, True)[0], "fail")
        self.assertEqual(list(outside.iterdir()), [outside / A])
        self.assertTrue((outside / A / "pack.json").exists())

    def release(self, *paths):
        entries = {f"high_{i:012x}": dict(id=f"high_{i:03d}", part=i) for i in (1, 2, 27)}
        scope = ("theme", "demo", "sea")
        file = self.folder / (BASE + ".json")
        file.write_text(json.dumps(dict(version=skin_registry.VERSION, limit=128, scope=scope, entries=entries)))
        with patch.object(skin_registry, "ROOT", self.folder):
            return theme_export.publish_packset(scope, [(p.stem, p) for p in paths])

    def test_missing_partial_skip_or_wrong_release_never_prunes(self):
        a = self.add(A)
        self.add(B, ids=["high_002"])
        c = self.package(C, ids=["high_027"])
        with patch("builtins.input", side_effect=AssertionError("不应请求清理")):
            self.assertEqual(self.batch(a, force=True), 0)  # 无清单
            self.release(a, c)
            self.assertEqual(self.batch(a, force=True), 0)  # 少一片
            self.release(a)
            self.assertEqual(self.batch(a), 0)  # 已装，跳过
            self.assertEqual(self.batch(a, a, force=True), 0)  # 同名
            self.assertEqual(self.batch(self.package(A, b"other"), force=True), 0)
        self.assertTrue((self.target / B).is_dir())

    def test_confirmed_full_set_only_moves_declared_and_matching_parts(self):
        self.add(BASE)
        self.add(BASE + "_z")
        self.add(C, ids=["high_027"])
        a = self.package(A)
        self.release(a)
        before = self.snapshot()
        with patch("builtins.input", side_effect=AssertionError("不应询问")):
            self.assertEqual(self.batch(a, dry=True), 0)
        self.assertEqual(before, self.snapshot())
        self.assertIn(C, self.output.getvalue())
        with patch("builtins.input", return_value="n") as prompt:
            self.assertEqual(self.batch(a, force=True), 0)
            prompt.assert_called_once()
        self.assertTrue((self.target / C).is_dir())
        with patch("builtins.input", return_value="y"):
            self.assertEqual(self.batch(a, force=True), 0)
        self.assertEqual({r[0] for r in ip.installed(self.target)}, {BASE, BASE + "_z", A})
        self.assertTrue(list(self.folder.glob(f"{ip.BACKUPS}/*/old/{C}/pack.json")))

    def test_retirement_must_match_scope_and_model_ids(self):
        self.add(B, ids=["high_999"])
        a = self.package(A)
        manifest = self.release(a)
        with patch("builtins.input", side_effect=AssertionError("不应询问")):
            self.assertEqual(self.batch(a, force=True), 0)
            data = json.loads(manifest.read_bytes())
            data["retired"] = {"../" + B: ["high_999"]}
            manifest.write_text(json.dumps(data))
            self.assertEqual(self.batch(a, force=True), 0)
        self.assertTrue((self.target / B).is_dir())

    def test_change_during_confirmation_keeps_replacement(self):
        self.add(A)
        path = self.package(A, b"other")

        def swap(_):
            self.assertEqual(ip.install(path, self.target, True)[0], "ok")
            return "yes"

        with patch("builtins.input", side_effect=swap):
            args = argparse.Namespace(uninstall=A, force=False, dry_run=False)
            self.assertEqual(ip.do_uninstall(args, self.target), 1)
        self.assertEqual((self.target / A / ip.BUNDLE_FMT.format(A)).read_bytes(), b"other")

    def test_export_requires_complete_non_cache_group_and_successful_bake(self):
        group = dict(groupId="demo", groupName="Demo")
        stages = dict(first=group, second=group)
        def build(*args, prepare_sets, **kwargs):
            releases = {p: [(A, self.folder / p / "demo.zip")] for p in theme_export.bake.BUILD_TARGET}
            if prepare_sets:
                for pairs in releases.values():
                    prepare_sets(pairs)
            return releases

        with patch.object(theme_export, "stage_table", return_value=stages), \
                patch.object(theme_export, "scenes_of_group") as scenes, \
                patch.object(theme_export, "collect_theme_models", return_value={"sea": dict(themeCn="", models=[1])}), \
                patch.object(theme_export, "write_pack", return_value=[(A, self.folder, 1)]), \
                patch.object(theme_export.bake, "build_many", side_effect=build) as batch, \
                patch.object(theme_export, "publish_packset") as publish:
            scenes.return_value = [("first", None)]
            theme_export.export_group("demo", unity="test")
            scenes.return_value += [("second", None)]
            theme_export.export_group("demo", unity="test", from_cache=True)
            batch.side_effect = RuntimeError("failed")
            with self.assertRaises(RuntimeError):
                theme_export.export_group("demo", unity="test")
            publish.assert_not_called()
            batch.side_effect = build
            theme_export.export_group("demo", unity="test")
            self.assertEqual(publish.call_count, 2)
            for platform in theme_export.bake.BUILD_TARGET:
                publish.assert_any_call(("theme", "demo", "sea"), [(A, self.folder / platform / "demo.zip")])

    def test_dual_install_rejects_drift_and_rolls_back_second_target(self):
        import bake
        with patch.object(bake, "REPO", self.folder):
            win = self.package(A, displayNames=["高地"]).rename(self.folder / "win.zip")
            mobile = self.package(A, data=b"mobile", platform="Android", displayNames=["高地"])
            releases = {ip.PLATFORM: [(A, win)], "Android": [(A, mobile)]}
            bake.install_many(releases)
            before = self.snapshot()
            self.package(A, platform="Android", displayNames=["漂移"])
            with self.assertRaises(ValueError):
                bake.install_many({"Android": [(A, mobile)]})
            self.assertEqual(before, self.snapshot())
            self.package(A, data=b"win2", displayNames=["高地"]).replace(win)
            self.package(A, data=b"mobile2", platform="Android", displayNames=["高地"])
            move = ip.move_folder

            def fail(src, dest):
                if dest == self.target / "Android" / A and "stage" in src.parts:
                    raise OSError("second target")
                move(src, dest)

            with patch.object(ip, "move_folder", side_effect=fail):
                with self.assertRaisesRegex(RuntimeError, "second target"):
                    bake.install_many(releases)
            self.assertEqual(before, self.snapshot())

    def test_dual_bake_shares_input_and_stops_before_publish(self):
        import bake
        meta = dict(version=1, unity=ip.UNITY, packId=A, ids=["high_001"], displayNames=["高地"])
        seen = []

        def run(project, unity, source, jobs, target):
            seen.append((target, source, id(jobs)))
            return [self.folder / "unused.zip"]

        with patch.object(bake, "REPO", self.folder), patch.object(bake, "stage"), \
                patch.object(bake, "snapshot", return_value={A: {}}) as snapshot, \
                patch.object(bake, "run_unity", side_effect=run), patch.object(bake, "publish") as publish, \
                patch.object(bake, "verify", side_effect=[(meta, 1), (dict(meta, ids=["high_002"]), 1)]):
            with self.assertRaisesRegex(ValueError, "双端存档键不一致"):
                bake.build_many([], install=True)
            snapshot.assert_called_once()
            self.assertEqual([e[0] for e in seen], [ip.PLATFORM, "Android"])
            self.assertEqual(seen[0][1:], seen[1][1:])
            publish.assert_not_called()

    def test_stale_versions_preserve_unrelated_files(self):
        import bake
        prefix = A + "-" + ip.PLATFORM + "-"
        old = self.package(A).rename(self.folder / (prefix + hashlib.sha256(b"data").hexdigest()[:12] + ".zip"))
        (self.folder / (prefix + "backup.zip")).write_bytes(b"mine")
        (self.folder / (prefix + "123456789abc.zip")).write_bytes(b"mine")
        self.assertEqual(bake.stale_versions(self.folder / (prefix + "fedcba987654.zip")), [old])

    def test_menu_force_does_not_prune(self):
        with patch("builtins.input", side_effect=["6", "", "demo.zip", "0"]), \
                patch.object(ip, "do_install") as call:
            self.assertEqual(ip.menu(self.target), 0)
        self.assertTrue(call.call_args.args[0].force)
        self.assertFalse(call.call_args.args[0].prune)


if __name__ == "__main__":
    unittest.main()
