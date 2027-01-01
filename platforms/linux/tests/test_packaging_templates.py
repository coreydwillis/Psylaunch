"""Tests for packaging templates and URI scheme registration."""
from __future__ import annotations

from pathlib import Path
import subprocess
import tarfile
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]


class TestPackagingTemplates(unittest.TestCase):
    def test_linux_package_template_and_uri_scheme(self) -> None:
        script = ROOT / "packaging" / "linux" / "package_linux.sh"
        self.assertTrue(script.is_file())
        with tempfile.TemporaryDirectory() as td:
            res = subprocess.run(
                ["bash", str(script), str(ROOT / "demo-game"), str(ROOT), td],
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(res.returncode, 0, res.stderr)
            tar_path = Path(res.stdout.strip().splitlines()[-1])
            self.assertTrue(tar_path.is_file())
            with tarfile.open(tar_path, "r:xz") as tf:
                names = set(tf.getnames())
                prefix = tar_path.name.removesuffix(".tar.xz")
                wrapper_text = tf.extractfile(f"{prefix}/skyline_sample").read().decode("utf-8")
                desktop_text = tf.extractfile(f"{prefix}/io.github.coreydwillis.SkylineSample.desktop").read().decode("utf-8")
            self.assertIn('PSYLAUNCH_INSTALL_DIR="$HERE"', wrapper_text)
            self.assertIn("Name=Skyline Sample", desktop_text)
            for req in (
                f"{prefix}/launcher.json",
                f"{prefix}/std_controls.json",
                f"{prefix}/LICENSE",
                f"{prefix}/THIRD_PARTY_NOTICES.md",
                f"{prefix}/install.sh",
                f"{prefix}/uninstall.sh",
                f"{prefix}/io.github.coreydwillis.SkylineSample.desktop",
            ):
                self.assertIn(req, names, f"Missing {req} in Linux package")

    def test_packaging_templates_present(self) -> None:
        for rel in (
            "packaging/windows/package_windows.ps1",
            "packaging/macos/package_macos.sh",
            "packaging/linux/package_linux.sh",
            "packaging/flatpak/template.yml",
            "packaging/workflows/update-psylaunch.yml",
            "docs/consuming.md",
            "THIRD_PARTY_NOTICES.md",
        ):
            self.assertTrue((ROOT / rel).is_file(), f"Missing {rel}")
        win_ps1 = (ROOT / "packaging" / "windows" / "package_windows.ps1").read_text(encoding="utf-8")
        self.assertIn("discord-$discordId", win_ps1)
        self.assertIn("register_uri_scheme.cmd", win_ps1)
        self.assertIn("$strings.strings.$nameKey", win_ps1)
        mac_sh = (ROOT / "packaging" / "macos" / "package_macos.sh").read_text(encoding="utf-8")
        self.assertIn("CFBundleDisplayName", mac_sh)
        self.assertIn("NSLocalNetworkUsageDescription", mac_sh)
        self.assertIn("CFBundleIconFile", mac_sh)
        flatpak = (ROOT / "packaging" / "flatpak" / "template.yml").read_text(encoding="utf-8")
        self.assertIn("--device=input", flatpak)
        self.assertIn("--socket=pulseaudio", flatpak)
        self.assertIn("hosting-options.json", flatpak)


if __name__ == "__main__":
    unittest.main()
