"""Phase 3 lifecycle unit and golden contract tests for Linux/Python core."""
from __future__ import annotations

import hashlib
import io
import json
import sys
import tarfile
import tempfile
import threading
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
LINUX_DIR = ROOT / "platforms" / "linux"
if str(LINUX_DIR) not in sys.path:
    sys.path.insert(0, str(LINUX_DIR))

from psylaunch_core import (  # noqa: E402
    GameAdapterRunner,
    PreparationCoordinator,
    SearchEnvironment,
    UpdateTransactionManager,
    check_for_updates,
    compare_semver,
    detect_install_mode,
    discover_game_installs,
    extract_gog_installer,
    generate_problem_report,
    inspect_gog_installer,
    is_portal_path,
    is_single_os_test_tag,
    is_trusted_github_url,
    load_manifest,
    normalize_game_path,
    parse_sha256_sums,
    redact_report_text,
    resolve_chosen_game_dir,
    safe_extract_tar_archive,
    select_latest_release,
    select_platform_asset,
    validate_archive_entry_path,
    verify_and_download_asset,
    verify_game_edition,
)

SHOWCASE_DIR = ROOT / "examples" / "starlight-odyssey"
DEMO_DIR = ROOT / "demo-game"
STD_PATH = ROOT / "core" / "std_controls.json"


class Phase3LifecycleTests(unittest.TestCase):
    def test_portal_path_preserved_without_resolving(self) -> None:
        portal = "/run/user/1000/doc/abcdef01/Starlight Odyssey"
        self.assertTrue(is_portal_path(portal))
        self.assertEqual(str(normalize_game_path(portal)), portal)

    def test_multi_store_discovery_steam_heroic_lutris_wine_bottles(self) -> None:
        manifest = load_manifest(SHOWCASE_DIR, platform="linux", environment="native", std_catalog_path=STD_PATH)
        with tempfile.TemporaryDirectory() as td:
            home = Path(td) / "home"
            steam_root = home / ".local" / "share" / "Steam"
            alt_steam = Path(td) / "AltSteam"
            steam_game = alt_steam / "steamapps" / "common" / "StarlightOdysseyCustom"
            steam_game.mkdir(parents=True)
            (steam_game / "starlight_core.pak").write_bytes(b"ok")
            (steam_root / "steamapps").mkdir(parents=True)
            (steam_root / "steamapps" / "libraryfolders.vdf").write_text(
                f'"libraryfolders" {{ "1" {{ "path" "{alt_steam}" }} }}\n',
                encoding="utf-8",
            )
            (alt_steam / "steamapps" / "appmanifest_999042.acf").write_text(
                '"AppState" { "installdir" "StarlightOdysseyCustom" }\n',
                encoding="utf-8",
            )

            heroic_game = Path(td) / "HeroicStore" / "SO"
            heroic_game.mkdir(parents=True)
            (heroic_game / "starlight_core.pak").write_bytes(b"ok")
            hcfg = home / ".config" / "heroic" / "gog_store" / "installed.json"
            hcfg.parent.mkdir(parents=True)
            hcfg.write_text(
                json.dumps({"installed": [{"appName": "1999042001", "install_path": str(heroic_game)}]}),
                encoding="utf-8",
            )

            lutris_game = Path(td) / "LutrisStore" / "SO"
            lutris_game.mkdir(parents=True)
            (lutris_game / "starlight_core.pak").write_bytes(b"ok")
            lcfg = home / ".local" / "share" / "lutris" / "games" / "starlight.yml"
            lcfg.parent.mkdir(parents=True)
            lcfg.write_text(f"game:\n  exe: {lutris_game / 'game.exe'}\n", encoding="utf-8")

            bottle_game = home / ".local" / "share" / "bottles" / "bottles" / "Gaming" / "drive_c" / "GOG Games" / "Starlight Odyssey"
            bottle_game.mkdir(parents=True)
            (bottle_game / "starlight_core.pak").write_bytes(b"ok")

            env = SearchEnvironment(home_dir=home, platform="linux", steam_roots=[steam_root])
            found = discover_game_installs(manifest, env)
            sources = {c.source for c in found}
            self.assertIn("steam", sources)
            self.assertIn("heroic", sources)
            self.assertIn("lutris", sources)
            self.assertIn("bottles", sources)

            self.assertEqual(resolve_chosen_game_dir(alt_steam, manifest), steam_game.resolve())

    def test_edition_sha256_classification_and_adapter_override(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game_dir = Path(td) / "game"
            game_dir.mkdir()
            pak = game_dir / "starlight_core.pak"
            supported_bytes = b"supported-edition"
            compat_bytes = b"compatible-edition"
            bad_bytes = b"encrypted-edition"
            h_sup = hashlib.sha256(supported_bytes).hexdigest()
            h_com = hashlib.sha256(compat_bytes).hexdigest()
            h_bad = hashlib.sha256(bad_bytes).hexdigest()

            custom_manifest_dir = Path(td) / "manifest"
            custom_manifest_dir.mkdir()
            launcher = json.loads((SHOWCASE_DIR / "launcher.json").read_text(encoding="utf-8"))
            launcher["capabilities"]["installer"]["editions"] = [
                {"id": "retail_gold_104", "labelKey": "edition.retail_gold_104", "status": "supported", "sha256": {"starlight_core.pak": h_sup}},
                {"id": "classic_102", "labelKey": "edition.classic_102", "status": "compatible", "sha256": {"starlight_core.pak": h_com}},
                {"id": "encrypted_archive", "labelKey": "edition.encrypted_archive", "status": "unsupported", "sha256": {"starlight_core.pak": h_bad}},
            ]
            (custom_manifest_dir / "launcher.json").write_text(json.dumps(launcher), encoding="utf-8")
            for f in ("strings.json", "hosting-options.json", "psylaunch.lock.json"):
                (custom_manifest_dir / f).write_text((SHOWCASE_DIR / f).read_text(encoding="utf-8"), encoding="utf-8")
            manifest = load_manifest(custom_manifest_dir, platform="linux", std_catalog_path=STD_PATH)

            pak.write_bytes(supported_bytes)
            r = verify_game_edition(game_dir, manifest)
            self.assertEqual((r.ready, r.status, r.edition_id), (True, "supported", "retail_gold_104"))

            pak.write_bytes(compat_bytes)
            r = verify_game_edition(game_dir, manifest)
            self.assertEqual((r.ready, r.status, r.edition_id), (True, "compatible", "classic_102"))

            pak.write_bytes(bad_bytes)
            r = verify_game_edition(game_dir, manifest)
            self.assertEqual((r.ready, r.status, r.edition_id), (False, "unsupported", "encrypted_archive"))

            pak.write_bytes(b"unknown-build")
            r = verify_game_edition(game_dir, manifest)
            self.assertEqual((r.ready, r.status), (True, "unknown"))

            runner = GameAdapterRunner(["python3", "adapter.py"], SHOWCASE_DIR, platform="linux")
            r_adapter = verify_game_edition(game_dir, manifest, adapter_runner=runner, data_dir=Path(td), invoke_adapter=True)
            self.assertEqual((r_adapter.ready, r_adapter.status), (True, "supported"))

            # Manifest with both hashed editions and unhashed fallback must still classify unknown hashes as unknown
            showcase_manifest = load_manifest(SHOWCASE_DIR, platform="linux", std_catalog_path=STD_PATH)
            r_showcase_unknown = verify_game_edition(game_dir, showcase_manifest, invoke_adapter=False)
            self.assertEqual((r_showcase_unknown.ready, r_showcase_unknown.status), (True, "unknown"))

    def test_gog_installer_parts_traversal_and_extract(self) -> None:
        manifest = load_manifest(SHOWCASE_DIR, platform="linux", std_catalog_path=STD_PATH)
        with tempfile.TemporaryDirectory() as td:
            dl = Path(td) / "dl"
            dl.mkdir()
            exe = dl / "setup_starlight_odyssey_1.0.exe"
            exe.write_bytes(b"stub")
            (dl / "setup_starlight_odyssey_1.0-1.bin").write_bytes(b"part1")

            info = inspect_gog_installer(dl, manifest)
            self.assertTrue(info.found)
            self.assertFalse(info.complete)
            self.assertEqual(info.missing_parts, ("setup_starlight_odyssey_1.0-2.bin",))

            with self.assertRaises(ValueError):
                validate_archive_entry_path(Path(td) / "out", "../evil.dll")
            with self.assertRaises(ValueError):
                validate_archive_entry_path(Path(td) / "out", "/etc/passwd")

            (dl / "setup_starlight_odyssey_1.0-2.bin").write_bytes(b"part2")
            dest = Path(td) / "Games" / "starlight_odyssey"

            def _fake_run_bad(cmd):
                if "--list" in cmd:
                    return 0, '- "../escape.pak"\n', ""
                return 0, "", ""

            with self.assertRaises(ValueError):
                extract_gog_installer(exe, manifest, dest_dir=dest, which_fn=lambda n: "/usr/bin/innoextract" if n == "innoextract" else None, run_cmd=_fake_run_bad)

            def _fake_run_ok(cmd):
                if "--list" in cmd:
                    return 0, '- "app/starlight_core.pak"\n', ""
                out_idx = cmd.index("--output-dir") + 1
                app_dir = Path(cmd[out_idx]) / "app"
                app_dir.mkdir(parents=True, exist_ok=True)
                (app_dir / "starlight_core.pak").write_bytes(b"game-data")
                return 0, "", ""

            final_dir = extract_gog_installer(exe, manifest, dest_dir=dest, which_fn=lambda n: "/usr/bin/innoextract" if n == "innoextract" else None, run_cmd=_fake_run_ok)
            self.assertTrue((final_dir / "starlight_core.pak").is_file())

            # unar path must validate entries with lsar -j and reject escaping link target before calling unar
            unar_called = False

            def _fake_unar_bad(cmd):
                nonlocal unar_called
                if cmd[0].endswith("lsar"):
                    payload = {"lsarContents": [{"XADFileName": "app/link", "XADIsLink": True, "XADLinkTarget": "../../etc/passwd"}]}
                    return 0, json.dumps(payload), ""
                unar_called = True
                return 0, "", ""

            with self.assertRaises(ValueError):
                extract_gog_installer(
                    exe,
                    manifest,
                    dest_dir=Path(td) / "Games" / "starlight_unar",
                    which_fn=lambda n: f"/usr/bin/{n}" if n in ("unar", "lsar") else None,
                    run_cmd=_fake_unar_bad,
                )
            self.assertFalse(unar_called)

            # Implausibly large .bin part index must fail safely without allocating 1..max_part
            huge_dl = Path(td) / "huge_dl"
            huge_dl.mkdir()
            (huge_dl / "setup_starlight_odyssey_1.0.exe").write_bytes(b"stub")
            (huge_dl / "setup_starlight_odyssey_1.0-2147483647.bin").write_bytes(b"bad")
            huge_info = inspect_gog_installer(huge_dl, manifest)
            self.assertTrue(huge_info.found)
            self.assertFalse(huge_info.complete)
            self.assertEqual(huge_info.expected_parts, ())

    def test_preparation_success_cancel_cleanup_and_log_export(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "starlight_core.pak").write_bytes(b"ok")

            runner = GameAdapterRunner(["python3", "adapter.py"], SHOWCASE_DIR, platform="linux")
            coord = PreparationCoordinator(data_dir, game_dir)
            events: list[tuple[float, str, str]] = []
            res = coord.run(runner, on_progress=lambda f, m, s: events.append((f, m, s)))
            self.assertTrue(res.ok)
            self.assertGreaterEqual(len(events), 3)

            # Cancel mid-stream and confirm partial staging output is cleaned up
            (data_dir / "partial.new").write_bytes(b"partial")
            coord_cancel = PreparationCoordinator(data_dir, game_dir)
            timer = threading.Timer(0.15, coord_cancel.cancel)
            timer.start()
            res_cancel = coord_cancel.run(runner, payload={"stepDelaySec": 0.4})
            timer.join(timeout=2.0)
            self.assertFalse(res_cancel.ok)
            self.assertTrue(res_cancel.canceled)
            self.assertFalse((data_dir / "prepare-staging").exists())
            self.assertFalse((data_dir / "partial.new").exists())

            log_file = Path(td) / "exported.log"
            coord_cancel.export_failure_log(log_file, extra_secrets=["super_secret_xyz"])
            self.assertTrue(log_file.is_file())
            self.assertNotIn(str(data_dir), log_file.read_text(encoding="utf-8"))

    def test_problem_report_golden_redaction(self) -> None:
        fixture = json.loads((ROOT / "tests" / "golden" / "problem_report.json").read_text(encoding="utf-8"))
        for case in fixture["redactionCases"]:
            out = redact_report_text(
                case["input"],
                home=case["home"],
                game_dir=case["gameDir"],
                data_dir=case["dataDir"],
                extra_secrets=case["extraSecrets"],
                custom_patterns=case["customPatterns"],
            )
            for req in case["mustContain"]:
                self.assertIn(req, out, f"{case['id']}: missing {req} in:\n{out}")
            for bad in case["mustNotContain"]:
                self.assertNotIn(bad, out, f"{case['id']}: leaked {bad} in:\n{out}")

        manifest = load_manifest(SHOWCASE_DIR, platform="linux", std_catalog_path=STD_PATH)
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            data_dir.mkdir()
            (data_dir / "starlight.log").write_text("Connecting to 10.20.30.40:27779 password=hiddenpw STARLIGHT_TOKEN=tok999\n", encoding="utf-8")
            report = generate_problem_report(
                manifest,
                data_dir=data_dir,
                game_dir=Path(td) / "game",
                edition_status="supported",
                settings={
                    "subtitles": True,
                    "access_token": "never_show_me",
                    "room_code": "MYSECRETROOM",
                    "roomcode": "MYROOM2",
                    "invite": "INV999",
                },
                extra_secrets=["never_show_me"],
            )
            self.assertNotIn("10.20.30.40", report)
            self.assertNotIn("hiddenpw", report)
            self.assertNotIn("tok999", report)
            self.assertNotIn("never_show_me", report)
            self.assertNotIn("MYSECRETROOM", report)
            self.assertNotIn("MYROOM2", report)
            self.assertNotIn("INV999", report)

    def test_updater_golden_contracts_redirect_block_sha256_and_rollback(self) -> None:
        fixture = json.loads((ROOT / "tests" / "golden" / "updater.json").read_text(encoding="utf-8"))
        for c in fixture["semverComparisons"]:
            self.assertEqual(compare_semver(c["a"], c["b"]), c["expected"], c)
        for c in fixture["singleOsTestTags"]:
            self.assertEqual(is_single_os_test_tag(c["tag"]), c["isSingleOs"], c)
        for c in fixture["trustedUrls"]:
            self.assertEqual(is_trusted_github_url(c["url"]), c["trusted"], c)

        sums = parse_sha256_sums(fixture["sha256Sums"])
        self.assertEqual(sums["starlight_odyssey_linux.tar.xz"], "a" * 64)

        sel = fixture["releaseSelection"]
        stable = select_latest_release(sel["releases"], sel["currentTag"], asset_prefix=sel["assetPrefix"], include_prereleases=False)
        self.assertIsNotNone(stable)
        self.assertEqual(stable.tag, sel["expectedStableTag"])
        pre = select_latest_release(sel["releases"], sel["currentTag"], asset_prefix=sel["assetPrefix"], include_prereleases=True)
        self.assertIsNotNone(pre)
        self.assertEqual(pre.tag, sel["expectedPrereleaseTag"])

        # Untrusted redirect blocked before trusting body
        with self.assertRaises(ValueError):
            check_for_updates(
                "coreydwillis/Psylaunch",
                "v1.2.0",
                fetcher=lambda _u, _h: (b"[]", "https://evil.example.com/releases"),
            )

        # SHA-256 mismatch rejected and .part cleaned
        asset = select_platform_asset(stable, "linux", asset_prefix=sel["assetPrefix"])
        self.assertIsNotNone(asset)
        with tempfile.TemporaryDirectory() as td:
            dest = Path(td) / "dl.tar.xz"
            with self.assertRaises(ValueError):
                verify_and_download_asset(
                    stable,
                    asset,
                    dest,
                    expected_sha256="f" * 64,
                    fetcher=lambda url, _h: (b"corrupted", url),
                )
            self.assertFalse(dest.exists())
            self.assertFalse(dest.with_name(dest.name + ".part").exists())

        # Flatpak portal / /usr fallback vs ~/.local swap
        fp_mode = detect_install_mode(Path("/home/u/.local/share/app"), platform_name="linux", flatpak_marker_exists=True)
        self.assertTrue(fp_mode.can_self_install)
        self.assertEqual(fp_mode.mode, "flatpak_portal")
        self.assertFalse(detect_install_mode(Path("/usr/lib/app"), platform_name="linux", flatpak_marker_exists=False).can_self_install)
        self.assertTrue(detect_install_mode(Path("/home/u/.local/share/app"), platform_name="linux", flatpak_marker_exists=False, home_dir=Path("/home/u")).can_self_install)
        self.assertFalse(detect_install_mode(Path("/Volumes/App/Starlight.app"), platform_name="macos").can_self_install)

        # Unsafe tar traversal rejected
        with tempfile.TemporaryDirectory() as td:
            bad_tar = Path(td) / "bad.tar.gz"
            with tarfile.open(bad_tar, "w:gz") as tf:
                info = tarfile.TarInfo(name="../escape.txt")
                info.size = 2
                tf.addfile(info, io.BytesIO(b"hi"))
            with self.assertRaises(ValueError):
                safe_extract_tar_archive(bad_tar, Path(td) / "extract")

        # Startup crash rollback simulation
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            install_dir = Path(td) / "app"
            backup_dir = Path(td) / "app.bak"
            install_dir.mkdir()
            backup_dir.mkdir()
            (install_dir / "version.txt").write_text("bad-v2", encoding="utf-8")
            (backup_dir / "version.txt").write_text("good-v1", encoding="utf-8")
            mgr = UpdateTransactionManager(data_dir)
            mgr.record_pending_boot_verify(version="v2.0.0", install_path=install_dir, backup_path=backup_dir, max_boot_attempts=2)
            self.assertEqual(mgr.on_startup_check(), "verifying")
            self.assertEqual(mgr.on_startup_check(), "rolled_back")
            self.assertEqual((install_dir / "version.txt").read_text(encoding="utf-8"), "good-v1")

        # End-to-end .tar.xz swap + mark_startup_healthy
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            install_dir = Path(td) / "app"
            install_dir.mkdir()
            (install_dir / "version.txt").write_text("v1.0.0", encoding="utf-8")
            archive = Path(td) / "update.tar.xz"
            with tarfile.open(archive, "w:xz") as tf:
                payload = b"v2.0.0"
                info = tarfile.TarInfo(name="starlight-launcher/version.txt")
                info.size = len(payload)
                tf.addfile(info, io.BytesIO(payload))
            mgr = UpdateTransactionManager(data_dir)
            mgr.apply_tar_swap(archive, install_dir, "v2.0.0")
            self.assertEqual((install_dir / "version.txt").read_text(encoding="utf-8"), "v2.0.0")
            bak_dir = install_dir.parent / f".{install_dir.name}.bak"
            self.assertTrue(bak_dir.is_dir())
            self.assertEqual(mgr.on_startup_check(), "verifying")
            mgr.mark_startup_healthy()
            self.assertFalse(bak_dir.exists())
            self.assertEqual(mgr.on_startup_check(), "none")

            # Missing backup during startup rollback reports rollback_failed
            mgr_missing = UpdateTransactionManager(Path(td) / "data_missing")
            mgr_missing.record_pending_boot_verify(
                version="v2.0.0",
                install_path=install_dir,
                backup_path=Path(td) / "missing.bak",
                max_boot_attempts=1,
            )
            self.assertEqual(mgr_missing.on_startup_check(), "rollback_failed")

            # Corrupted update-state.json must surface rollback_failed instead of returning none
            mgr_bad = UpdateTransactionManager(Path(td) / "data_bad")
            mgr_bad.state_path.parent.mkdir(parents=True, exist_ok=True)
            mgr_bad.state_path.write_text("{truncated", encoding="utf-8")
            self.assertEqual(mgr_bad.on_startup_check(), "rollback_failed")

    def test_launcher_state_settings_persistence_and_play_nonzero(self) -> None:
        from psylaunch_core import LauncherState, RuntimeSession

        manifest = load_manifest(ROOT / "demo-game", platform="linux", std_catalog_path=STD_PATH)
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"")

            session = RuntimeSession(manifest, data_dir=data_dir, game_dir=game_dir)
            session.set_game_dir(game_dir)
            session.set_value("show_fps", True)
            session.set_value("appearance", "dark")
            session.set_value("update_channel", "prerelease")

            reloaded = RuntimeSession(manifest, data_dir=data_dir, game_dir=Path(LauncherState(data_dir).game_dir))
            self.assertEqual(reloaded.game_dir, game_dir.resolve())
            self.assertTrue(reloaded.get_value("show_fps"))
            self.assertEqual(reloaded.get_value("appearance"), "dark")
            self.assertEqual(reloaded.get_value("update_channel"), "prerelease")

            self.assertTrue(reloaded.restore_tab_defaults("display"))
            self.assertFalse(reloaded.get_value("show_fps"))

            # Nonzero --play exit does not roll back when on_launched marked healthy
            from psylaunch_gtk.__main__ import run_headless_play

            mgr = UpdateTransactionManager(data_dir)
            mgr.record_pending_boot_verify(version="v2.0.0", install_path=Path(td) / "app", backup_path=Path(td) / "bak", max_boot_attempts=2)
            self.assertEqual(mgr.on_startup_check(), "verifying")
            from psylaunch_core import LaunchPlan
            orig_assemble = reloaded.assemble_launch_plan
            reloaded.assemble_launch_plan = lambda _r=None, **_kw: LaunchPlan(  # type: ignore[method-assign]
                executable="/bin/sh",
                args=["-c", "exit 3"],
                cwd=str(game_dir),
                env={},
                preflight_warnings=[],
            )
            try:
                rc = run_headless_play(reloaded, None, dry_run=False, launch_plan_out=None, on_launched=mgr.mark_startup_healthy)
            finally:
                reloaded.assemble_launch_plan = orig_assemble  # type: ignore[method-assign]
            self.assertEqual(rc, 3)
            self.assertEqual(mgr.on_startup_check(), "none")

    def test_flatpak_streaming_etag_and_watchdog(self) -> None:
        import os
        import time
        from datetime import datetime, timedelta, timezone
        from psylaunch_core import (
            FlatpakNoUpdateError,
            HttpFetchResult,
            LauncherState,
            UpdateCanceledError,
            check_for_updates_detailed,
            flatpak_app_id,
            flatpak_branch,
            flatpak_error_ui_key,
            flatpak_progress_percent,
            install_flatpak_update,
            is_flatpak,
            restart_flatpak,
            stream_trusted_file,
        )

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            # 1. Flatpak helpers
            fake_root = root / "fp_root"
            fake_root.mkdir()
            self.assertFalse(is_flatpak(fake_root))
            (fake_root / ".flatpak-info").write_text(
                "[Application]\nname=io.example.Launcher\n[Instance]\nbranch=beta\n",
                encoding="utf-8",
            )
            self.assertTrue(is_flatpak(fake_root))
            self.assertEqual(flatpak_branch(fake_root), "beta")
            self.assertEqual(flatpak_app_id(fake_root), "io.example.Launcher")
            self.assertEqual(flatpak_progress_percent({"n_ops": 2, "op": 1, "progress": 50}), 75)
            self.assertEqual(flatpak_error_ui_key("org.freedesktop.portal.Error.NotSupported"), "ui.update.flatpak_not_supported")
            self.assertEqual(flatpak_error_ui_key("org.freedesktop.portal.Error.AccessDenied"), "ui.update.flatpak_access_denied")
            self.assertIsNone(flatpak_error_ui_key("org.example.Other"))

            seen_fp_pct: list[int] = []
            ev = threading.Event()
            install_flatpak_update(
                on_progress=seen_fp_pct.append,
                cancel_event=ev,
                portal_runner=lambda cb, _ev: cb(42) if cb else None,
            )
            self.assertEqual(seen_fp_pct, [42])
            with self.assertRaises(FlatpakNoUpdateError):
                install_flatpak_update(portal_runner=lambda _cb, _ev: (_ for _ in ()).throw(FlatpakNoUpdateError("empty")))
            spawned: list[list[str]] = []
            restart_flatpak(["/app/bin/psylaunch"], spawn_runner=spawned.append)
            self.assertEqual(spawned, [["/app/bin/psylaunch"]])

            # 2. LauncherState persistence for dismissed tag, ETag, rate-limit backoff
            state_dir = root / "state"
            st = LauncherState(state_dir)
            future_utc = (datetime.now(timezone.utc) + timedelta(minutes=10)).strftime("%Y-%m-%dT%H:%M:%SZ")
            st.set_dismissed_update_tag("v3.2.1")
            st.set_update_etag('"etag-py"')
            st.set_update_rate_limit_reset_utc(future_utc)
            self.assertTrue(st.is_update_rate_limited())
            st2 = LauncherState(state_dir)
            self.assertEqual(st2.dismissed_update_tag, "v3.2.1")
            self.assertEqual(st2.update_etag, '"etag-py"')
            self.assertEqual(st2.update_rate_limit_reset_utc, future_utc)

            # 3. Streaming download progress, cancel cleanup, max_bytes, size mismatch
            big = b"A" * 150_000
            cancel_ev = threading.Event()
            cancel_dest = root / "cancel.tar.xz"
            hits: list[int] = []

            def _on_prog(w: int, _t: int) -> None:
                hits.append(w)
                cancel_ev.set()

            with self.assertRaises(UpdateCanceledError):
                stream_trusted_file(
                    "https://objects.githubusercontent.com/a/big.tar.xz",
                    cancel_dest,
                    expected_size=len(big),
                    max_bytes=1_000_000,
                    cancel_event=cancel_ev,
                    on_progress=_on_prog,
                    fetcher=lambda u, _h: (big, u),
                )
            self.assertGreaterEqual(len(hits), 1)
            self.assertFalse(cancel_dest.exists())
            with self.assertRaises(ValueError):
                stream_trusted_file(
                    "https://objects.githubusercontent.com/a/big.tar.xz",
                    root / "over.tar.xz",
                    expected_size=1024,
                    max_bytes=100,
                    fetcher=lambda u, _h: (b"x" * 1024, u),
                )
            with self.assertRaises(ValueError):
                stream_trusted_file(
                    "https://objects.githubusercontent.com/a/sm.tar.xz",
                    root / "mm.tar.xz",
                    expected_size=10,
                    max_bytes=100_000,
                    fetcher=lambda u, _h: (b"x" * 20, u),
                )

            # 4. ETag 304 cache reuse & 429 rate-limit backoff
            cache_path = root / "updates" / "releases-cache.json"
            rel_body = json.dumps([
                {
                    "tag_name": "v2.0.0",
                    "name": "Rel 2",
                    "body": "notes",
                    "html_url": "https://github.com/coreydwillis/Psylaunch/releases/tag/v2.0.0",
                    "draft": False,
                    "prerelease": False,
                    "assets": [
                        {
                            "name": "Psylaunch-linux-x64.tar.xz",
                            "browser_download_url": "https://objects.githubusercontent.com/a/p.tar.xz",
                            "size": 5,
                            "digest": "sha256:" + "a" * 64,
                        }
                    ],
                }
            ]).encode("utf-8")
            now_fixed = datetime(2027, 1, 2, 0, 0, 0, tzinfo=timezone.utc)
            r200 = check_for_updates_detailed(
                "coreydwillis/Psylaunch",
                "v0.1.0",
                cache_path=cache_path,
                now_utc=now_fixed,
                http_fetcher=lambda u, _h: HttpFetchResult(200, rel_body, u, etag='"e1"'),
            )
            self.assertEqual(r200.status, "ok")
            self.assertIsNotNone(r200.update)
            self.assertEqual(r200.update.tag, "v2.0.0")
            self.assertEqual(r200.update.assets[0].size, 5)

            seen_inm: list[str | None] = []

            def _fetch_304(u: str, h: dict[str, str]) -> HttpFetchResult:
                seen_inm.append(h.get("If-None-Match"))
                return HttpFetchResult(304, b"", u, etag='"e1"')

            r304 = check_for_updates_detailed(
                "coreydwillis/Psylaunch",
                "v0.1.0",
                etag='"e1"',
                cache_path=cache_path,
                now_utc=now_fixed,
                http_fetcher=_fetch_304,
            )
            self.assertEqual(seen_inm, ['"e1"'])
            self.assertEqual(r304.status, "not_modified")
            self.assertEqual(r304.update.tag, "v2.0.0")

            r429 = check_for_updates_detailed(
                "coreydwillis/Psylaunch",
                "v0.1.0",
                cache_path=cache_path,
                now_utc=now_fixed,
                http_fetcher=lambda u, _h: HttpFetchResult(429, b"", u, retry_after=120),
            )
            self.assertEqual(r429.status, "rate_limited")
            self.assertTrue(bool(r429.rate_limit_reset_utc))
            r_skip = check_for_updates_detailed(
                "coreydwillis/Psylaunch",
                "v0.1.0",
                rate_limit_reset_utc=r429.rate_limit_reset_utc,
                cache_path=cache_path,
                now_utc=now_fixed,
                http_fetcher=lambda _u, _h: (_ for _ in ()).throw(AssertionError("should not fetch while rate limited")),
            )
            self.assertEqual(r_skip.status, "rate_limited")

            # 5. Real /bin/sh watchdog success confirmation removes backup
            tx_ok = UpdateTransactionManager(root / "wd_ok")
            inst_ok = root / "inst_ok"
            bak_ok = root / "bak_ok"
            inst_ok.mkdir()
            bak_ok.mkdir()
            (inst_ok / "v.txt").write_text("v2", encoding="utf-8")
            (bak_ok / "v.txt").write_text("v1", encoding="utf-8")
            ok_cmd = [sys.executable, "-c", "import os, pathlib; pathlib.Path(os.environ['PSYLAUNCH_UPDATE_STARTED']).write_text('', encoding='utf-8')"]
            tx_ok.launch_watchdog_relaunch(pid=0, launch_argv=ok_cmd, install_dir=inst_ok, backup_dir=bak_ok, old_version="v1.0.0", wait_seconds=3)
            deadline = time.time() + 4.0
            while bak_ok.exists() and time.time() < deadline:
                time.sleep(0.05)
            self.assertFalse(bak_ok.exists(), "Watchdog did not remove backup after startup confirmation")
            self.assertEqual((inst_ok / "v.txt").read_text(encoding="utf-8"), "v2")
            self.assertIsNone(tx_ok.take_failed_update_note())

            # confirm_watchdog_started rejects invalid path and marks healthy for valid path
            prev_env = os.environ.get("PSYLAUNCH_UPDATE_STARTED")
            try:
                os.environ["PSYLAUNCH_UPDATE_STARTED"] = str(root / "watchdog-started-outside")
                self.assertFalse(tx_ok.confirm_watchdog_started())
                valid_marker = tx_ok.data_dir / "updates" / "watchdog-started-valid"
                tx_ok.record_pending_boot_verify(version="v2.0.0", install_path=inst_ok, backup_path=bak_ok)
                os.environ["PSYLAUNCH_UPDATE_STARTED"] = str(valid_marker)
                self.assertTrue(tx_ok.confirm_watchdog_started())
                self.assertTrue(valid_marker.is_file())
                self.assertEqual(tx_ok.on_startup_check(), "none")
            finally:
                if prev_env is not None:
                    os.environ["PSYLAUNCH_UPDATE_STARTED"] = prev_env
                else:
                    os.environ.pop("PSYLAUNCH_UPDATE_STARTED", None)

            # 6. Real /bin/sh watchdog timeout rolls back and writes failed note
            tx_rb = UpdateTransactionManager(root / "wd_rb")
            inst_rb = root / "inst_rb"
            bak_rb = root / "bak_rb"
            inst_rb.mkdir()
            bak_rb.mkdir()
            (inst_rb / "v.txt").write_text("bad-v2", encoding="utf-8")
            (bak_rb / "v.txt").write_text("good-v1", encoding="utf-8")
            tx_rb.record_pending_boot_verify(version="v2.0.0", install_path=inst_rb, backup_path=bak_rb, max_boot_attempts=2)
            tx_rb.launch_watchdog_relaunch(pid=0, launch_argv=["/bin/true"], install_dir=inst_rb, backup_dir=bak_rb, old_version="v1.0.0", wait_seconds=1)
            deadline = time.time() + 4.0
            while not tx_rb.failed_note_path.is_file() and time.time() < deadline:
                time.sleep(0.05)
            self.assertEqual((inst_rb / "v.txt").read_text(encoding="utf-8"), "good-v1")
            self.assertEqual(tx_rb.on_startup_check(), "none")
            self.assertEqual(tx_rb.take_failed_update_note(), "v1.0.0")
            self.assertIsNone(tx_rb.take_failed_update_note())

            # 7. Safe asset filename validation
            from psylaunch_core import is_safe_asset_name, safe_asset_download_path
            for bad_name in ("../escape.tar.xz", "/abs.tar.xz", "a/b.tar.xz", "CON.exe", "bad.", "bad "):
                self.assertFalse(is_safe_asset_name(bad_name), bad_name)
                with self.assertRaises(ValueError):
                    safe_asset_download_path(root / "updates", bad_name)
            self.assertTrue(is_safe_asset_name("Psylaunch-linux-x64.tar.xz"))
            safe_dl = safe_asset_download_path(root / "updates", "Psylaunch-linux-x64.tar.xz")
            self.assertEqual(safe_dl.name, "Psylaunch-linux-x64.tar.xz")

            # 8. Real /bin/sh watchdog persists rollback_failed when backup is missing
            tx_rbf = UpdateTransactionManager(root / "wd_rbf")
            inst_rbf = root / "inst_rbf"
            bak_rbf = root / "bak_rbf_missing"
            inst_rbf.mkdir()
            (inst_rbf / "v.txt").write_text("bad-v2", encoding="utf-8")
            tx_rbf.record_pending_boot_verify(version="v2.0.0", install_path=inst_rbf, backup_path=bak_rbf, max_boot_attempts=2)
            tx_rbf.launch_watchdog_relaunch(pid=0, launch_argv=["/bin/true"], install_dir=inst_rbf, backup_dir=bak_rbf, old_version="v1.0.0", wait_seconds=1)
            deadline = time.time() + 4.0
            while time.time() < deadline:
                if tx_rbf.state_path.is_file() and "rollback_failed" in tx_rbf.state_path.read_text(encoding="utf-8"):
                    break
                time.sleep(0.05)
            self.assertEqual(tx_rbf.on_startup_check(), "rollback_failed")


if __name__ == "__main__":
    unittest.main()
