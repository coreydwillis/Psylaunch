# Psylaunch

A reusable cross-platform native game launcher framework for Windows, macOS and Linux. Extracted from the launcher foundations in [Brain Tumbler](https://github.com/coreydwillis/brain-tumbler) and informed by [DCotE Launcher](https://github.com/coreydwillis/DCotE-Launcher), with optional multiplayer integration powered by [PsyNet Server](https://github.com/coreydwillis/psynet-server).

## How It Works

Each consuming game defines **what** its launcher offers, while Psylaunch owns **how** it renders and runs on every operating system:

- **Game Definition (owned by each game repository):**
  - `launcher.json`: branding, capabilities, tabs, sections, settings controls, platform filters and bindings.
  - `strings.json`: all user-facing copy (zero UI text hardcoded in platform shells).
  - **Game Adapter:** one cross-platform executable or script handling custom detection, patching, recompilation or launch logic over JSON-over-stdio.
- **Native OS Shells (owned by Psylaunch):**
  - **Windows:** C# WinForms with DPI-scaled Fluent 2 controls (`100%` to `200%+` scaling, light/dark/High Contrast themes, no WebView bloat).
  - **macOS:** Swift + SwiftUI and AppKit (`FormStyle.grouped`, native menus and file panels).
  - **Linux (Desktop, SteamOS and Bazzite):** Python 3 + GTK 4 and `libadwaita` (Flatpak and XDG Desktop Portal ready, with `--play` headless launch for Steam Gaming Mode).

## What Psylaunch Provides

- **Native Control Catalog & `std.*` Presets:** Toggles, non-truncating dropdown choices, segmented controls, sliders, text and secret inputs, color pickers, portal-safe path pickers, action rows, conflict-swapping key/gamepad rebind tables and reorderable lists (for mod packs or level lists). Shared `std.*` controls (resolution, frame rate cap, VSync, FOV, subtitles, audio, appearance, update channel) can be used as-is, customized or omitted per game.
- **Platform & Environment Filtering:** Restrict tabs, controls or individual choice entries to specific OSes (`windows`, `macos`, `linux`), environments (`native`, `flatpak`, `steam_deck`) or live capabilities. Every OS restriction requires a `platformReason`, enabling automatic *"What's Different Across Platforms"* documentation generation.
- **Unified Home, Search & Lifecycle:**
  - Full-window Home landing page with hero banner, `Menu` (including *Settings*), update `InfoBar`, primary `Launch` button with live process tracking (`Launch` -> `Starting...` -> `Running`), quick-action rows and verified game-copy footer.
  - Automatic ranked **Settings Search**, sidebar navigation with a *Back* button to Home, and per-page *Restore Defaults* generated directly from the resolved schema.
  - Multi-store **Game Finder** (Steam, GOG, CrossOver, Whisky, Heroic, Lutris, Bottles, Wine), SHA-256 edition verification and drag-and-drop **GOG offline backup installer** extraction into user-writable folders.
  - Standard **First-Run Preparation / Recomp** progress modal, redacted **Problem Reports**, and transactional **GitHub Releases Self-Updater** with HTTPS host allowlisting, SHA-256 verification and startup-crash rollback.
- **Optional PsyNet Multiplayer:** Complete opt-out (`multiplayer.enabled: false`, zero network traffic or UI rows) or opt-in `PSYRELAY1` UDP directory polling, URI and Discord Join handoff, and selectable UI modes:
  - `in_game_lobby` (Brain Tumbler style): live player-count badge on Home plus a schema-driven *Hosting* tab with setup JSON import/export.
  - `launcher_room_browser` (DCotE style): built-in *Public Games* room list plus quick Host/Join controls.
- **5-Gate Cross-OS Parity CI:** Schema/string lint, 3-OS headless `--dump-ui-tree` diffs, golden behavioral/search/launch-plan tests, 3-OS light/dark/DPI `--snapshot` clipping checks and consumer canary validation.

## Consuming Psylaunch

Consuming games pin an immutable Psylaunch release tag in `psylaunch.lock.json` (`repo`, `version`, `commit`, `sha256`). At build time, a fetch helper verifies the release source tarball against its SHA-256 checksum before extraction and compiles Psylaunch directly into the game's self-contained native `.exe`, `.app`/`.dmg`, `.tar.xz` and `.flatpak`.

- Players download one native app per game with its own icon, `appId`, URI handlers and code signature. No separate runtime is needed.
- Developers can test local changes without touching lockfiles using `PSYLAUNCH_PATH=../Psylaunch`.
- Tagged Psylaunch releases can open reviewable draft PRs in consumer repositories to update `psylaunch.lock.json` with changelogs and 3-OS UI diffs.
- Offline checksum-verified tarballs avoid runtime remote code loading and satisfy Flathub reproducible-build rules.

## Rendered 3-OS UI Showcase

All 3 native shells below render the exact same clean-room manifest ([`examples/starlight-odyssey/`](examples/starlight-odyssey/README.md)) directly from CI with zero game-specific UI code in any OS shell. Platform-filtered items automatically differ where declared (for example, *Borderless Window* on Windows and *Gamescope Compositor* on Linux).

| View | Windows (WinForms, Fluent 2) | macOS (SwiftUI / AppKit) | Linux (GTK 4 + libadwaita) |
| --- | --- | --- | --- |
| **Home (Dark)** | ![Windows Home Dark](docs/screenshots/windows-home-dark.png) | ![macOS Home Dark](docs/screenshots/macos-home-dark.png) | ![Linux Home Dark](docs/screenshots/linux-home-dark.png) |
| **Display (Light)** | ![Windows Display Light](docs/screenshots/windows-display-light.png) | ![macOS Display Light](docs/screenshots/macos-display-light.png) | ![Linux Display Light](docs/screenshots/linux-display-light.png) |
| **Mods & Fixes (Dark)** | ![Windows Mods Dark](docs/screenshots/windows-mods-dark.png) | ![macOS Mods Dark](docs/screenshots/macos-mods-dark.png) | ![Linux Mods Dark](docs/screenshots/linux-mods-dark.png) |
| **Hosting (Dark)** | ![Windows Hosting Dark](docs/screenshots/windows-hosting-dark.png) | ![macOS Hosting Dark](docs/screenshots/macos-hosting-dark.png) | ![Linux Hosting Dark](docs/screenshots/linux-hosting-dark.png) |

## Documentation & Roadmap

- [Starlight Odyssey Showcase Example](examples/starlight-odyssey/README.md)
- [Architecture & Specification](docs/architecture.md)
- [Manifest Schemas & Compatibility](docs/schemas.md)
- [Standard Control Library (`std.*`)](docs/std-controls.md)
- [Game Adapter Protocol & Config Drivers](docs/game-adapter.md)
- [Contributing](CONTRIBUTING.md)
- [Security Policy](SECURITY.md)
- [Code of Conduct](CODE_OF_CONDUCT.md)
- [Project Guidance](AGENTS.md)
- [Issue Tracker & Phase 1-5 Milestones](https://github.com/coreydwillis/Psylaunch/issues) (originating from [brain-tumbler#583](https://github.com/coreydwillis/brain-tumbler/issues/583))

## Status

Phases 1, 2, and 3 are complete: Draft 2020-12 JSON Schemas, `std.*` Standard Control Library, Game Adapter protocol, 3-OS native GUI shells (Windows C# 7.3 Fluent 2 WinForms, macOS SwiftUI/AppKit, Linux GTK 4 + `libadwaita`), 4-gate cross-OS parity CI (Gates 1-4), multi-store Game Finder and GOG offline installer extraction (`#10`), streaming First-Run Preparation modal and redacted Problem Reports (`#11`), transactional GitHub Releases Self-Updater with rollback (`#12`), the `examples/starlight-odyssey/` showcase with real 3-OS screenshots (`#19`), and shared theme tokens and PsyNet session/status schemas (`#31`). Phase 4 (PsyNet multiplayer integration, `#13`) and Phase 5 (packaging, consumer migrations, and Gate 5 canary CI, `#14`, `#15`) are next.

## License

MIT licensed. See [LICENSE](LICENSE).
