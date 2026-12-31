# Starlight Odyssey (Showcase Example)

`examples/starlight-odyssey/` is a clean-room, MIT-licensed fictional game launcher manifest that shows what consuming games can build with **Psylaunch** without writing OS-specific UI code.

## Files in This Example

- [`launcher.json`](launcher.json): branding, multi-store `capabilities.installer` (`locators`, `steamAppId`, `gogGameIds`, `gogInstallerPrefix`, `gogBinParts`, SHA-256 `editions`), `updater`, `recomp`, `problemReport`, `settingsSchema` v2 migration, Home layout, and 6 declarative tabs mixing `std.*` controls with custom controls and predicates.
- [`strings.json`](strings.json): all user-facing copy and search keywords (zero inline UI strings in OS shells).
- [`hosting-options.json`](hosting-options.json): `in_game_lobby` multiplayer modes, worlds, and mode-filtered rules.
- [`psylaunch.lock.json`](psylaunch.lock.json): example pinned Psylaunch release descriptor.
- [`PLATFORMS.md`](PLATFORMS.md): auto-generated table of every OS-restricted control and choice (`platformReason`).
- [`adapter.py`](adapter.py): cross-platform JSON-over-stdio protocol v1 Game Adapter implementing `detect_game`, `verify_edition`, streaming `prepare_install`, `on_setting_changed`, `run_action`, and `build_launch_plan`.
- [`assets/icon.svg`](assets/icon.svg): clean-room vector icon.

## Try It Locally

Validate Gate 1 schema rules and platform-difference documentation:

```sh
python3 tools/lint_manifest.py examples/starlight-odyssey --check-platform-docs examples/starlight-odyssey/PLATFORMS.md
```

Run the Linux GTK 4 + `libadwaita` shell against this manifest:

```sh
/usr/bin/python3 platforms/linux/psylaunch-linux --demo examples/starlight-odyssey --theme dark
```

## Rendered 3-OS Screenshots

Captured directly by Parity CI (Gates 1-4) from the exact manifest files in this folder:

| View | Windows | macOS | Linux |
| --- | --- | --- | --- |
| **Home (Dark)** | ![Windows Home Dark](../../docs/screenshots/windows-home-dark.png) | ![macOS Home Dark](../../docs/screenshots/macos-home-dark.png) | ![Linux Home Dark](../../docs/screenshots/linux-home-dark.png) |
| **Display (Light)** | ![Windows Display Light](../../docs/screenshots/windows-display-light.png) | ![macOS Display Light](../../docs/screenshots/macos-display-light.png) | ![Linux Display Light](../../docs/screenshots/linux-display-light.png) |
| **Mods & Fixes (Dark)** | ![Windows Mods Dark](../../docs/screenshots/windows-mods-dark.png) | ![macOS Mods Dark](../../docs/screenshots/macos-mods-dark.png) | ![Linux Mods Dark](../../docs/screenshots/linux-mods-dark.png) |
| **Hosting (Dark)** | ![Windows Hosting Dark](../../docs/screenshots/windows-hosting-dark.png) | ![macOS Hosting Dark](../../docs/screenshots/macos-hosting-dark.png) | ![Linux Hosting Dark](../../docs/screenshots/linux-hosting-dark.png) |
