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
  - Brain Tumbler-style Home landing page with hero banner, update `InfoBar`, primary `Launch` button with live process tracking (`Launch` -> `Starting...` -> `Running`), quick-action rows and verified game-copy footer.
  - Automatic ranked **Settings Search** and per-page *Restore Defaults* generated directly from the resolved schema.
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

## Documentation & Roadmap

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

Phase 1 complete (Draft 2020-12 JSON Schemas, `std.*` Standard Control Library, Game Adapter protocol, synthetic `demo-game/` fixture, and Gate 1 manifest linter). Phase 2 core runtime (`PsylaunchCore` Config Drivers, automatic Settings Search, Game Adapter runner, and 3-OS Gate 3 golden contract CI across Python, Swift and C# 7.3) is implemented; native GUI shells (`#6`, `#7`, `#8`) and Gates 2/4 visual parity CI (`#9`) are next.

## License

MIT licensed. See [LICENSE](LICENSE).
