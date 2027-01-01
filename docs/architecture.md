# Psylaunch Architecture & Specification

This document defines the architecture, manifest contracts, native UI mapping, Game Adapter protocol, PsyNet integration and cross-OS parity pipeline for **Psylaunch** (`coreydwillis/Psylaunch`).

It originated from the design discussion in [coreydwillis/brain-tumbler#583](https://github.com/coreydwillis/brain-tumbler/issues/583).

## 1. Goals and Reference Consumers

Psylaunch extracts reusable launcher infrastructure into one versioned repository so multiple game projects share the same clean, native UX, updater, installer and optional multiplayer plumbing without duplicating OS-specific UI code.

- **Primary UI & UX Reference:** [Brain Tumbler](https://github.com/coreydwillis/brain-tumbler) (landing page hierarchy, instant settings search, Hosting setup and in-game multiplayer handoff, redacted problem reports, transactional updates).
- **Second Reference Consumer:** [DCotE Launcher](https://github.com/coreydwillis/DCotE-Launcher) (mod-pack load-order management, in-launcher public room browser mode and OS-specific graphics capability filtering such as macOS MetalFX).

Key rules:

- Zero game-specific pages, control layouts, defaults or user-facing strings live inside the Windows, macOS or Linux shells.
- Windows, macOS and Linux stay closely aligned in layout, terminology, ordering, focus behavior and accessibility labels while respecting native OS conventions.
- Consuming games pin immutable releases via `psylaunch.lock.json` and never break when `main` advances.

## 2. Three-Layer Architecture

```text
1. Game Definition (owned by consumer repo: Brain Tumbler, DCotE, etc.)
   - launcher.json   (branding, capabilities, tabs, std.* + custom controls)
   - strings.json    (all user-facing copy; zero UI strings in OS shells)
   - Game Adapter    (single cross-platform JSON-over-stdio hook executable)
          |
          v  Validated schema + JSON/IPC contract
2. Launcher Framework Core (owned by Psylaunch)
   - Schema validator & settings migration engine
   - Auto-generated settings search index
   - In-process config drivers (launcher_json, ini, launch_plan)
   - Game finder, GOG/archive extractor & self-updater
   - Optional PsyNet client (PSYRELAY1)
          |
          +------------------------+------------------------+
          v                        v                        v
3a. Windows Shell          3b. macOS Shell          3c. Linux Shell
    C# WinForms Fluent         Swift + SwiftUI /        Python 3 + GTK 4 +
    (DPI-scaled Theme.cs)      AppKit                   libadwaita (+Flatpak)
```

Why keep these three native toolkits:

- **Windows:** C# WinForms with a DPI-scaled (`100%` to `200%+`) Fluent 2 renderer ships as a compact native executable with light/dark mode, Windows accent color, High Contrast support and no WebView runtime overhead.
- **macOS:** SwiftUI and AppKit (`FormStyle.grouped`, native menus, `NSOpenPanel`) match macOS System Settings conventions directly.
- **Linux (Desktop, SteamOS and Bazzite):** Python 3 + GTK 4 + `libadwaita` integrates natively with GNOME/KDE portals, Flatpak sandboxes and Steam Deck Desktop/Gaming Mode.

## 3. Declarative Manifests

Four JSON files define the contract between Psylaunch and each consuming game:

| File | Owner | Purpose |
| :--- | :--- | :--- |
| `launcher.json` | Consumer | Product identity, capabilities, tabs, sections, controls, `std.*` usages, platform filters and bindings |
| `strings.json` | Consumer | All user-facing labels, subtitles, tooltips, keywords and error messages |
| `hosting-options.json` | Consumer (optional) | Modes, maps/worlds and mode-filtered rules for the `in_game_lobby` Hosting tab |
| `psylaunch.lock.json` | Consumer | Pinned Psylaunch release (`repo`, `version`, `commit`, `sha256`) |

### Standard Controls (`std.*`) and Platform Filtering

Every tab, section, control and `choice` entry supports declarative `platforms` (`windows`, `macos`, `linux`), `environments` (`native`, `flatpak`, `steam_deck`), and `visibleWhen` / `enabledWhen` predicates. Any entry restricting `platforms` must provide a `platformReason`, which feeds an auto-generated *"What's Different Across Platforms"* Markdown table.

```json
{
  "id": "anti_aliasing",
  "use": "std.graphics.anti_aliasing",
  "choices": [
    { "value": 0, "labelKey": "opt_off" },
    {
      "value": 4,
      "labelKey": "opt_msaa_4x",
      "platforms": ["windows", "linux"],
      "platformReason": "Uses MSAA on Direct3D and Vulkan backends."
    },
    {
      "value": 8,
      "labelKey": "opt_metalfx",
      "platforms": ["macos"],
      "platformReason": "Uses Apple Silicon MetalFX upscaling."
    }
  ]
}
```

For any `std.*` control, a game can:

1. **Use as-is** by mapping its storage binding.
2. **Customize** bounds, step, defaults, choices, platform filters or description.
3. **Omit or replace** it with a custom game-specific control.

Planned `std.*` families:

- `std.display.*`: `resolution` (monitor and Steam Deck `1280x800` aware), `window_mode`, `vsync`, `frame_rate_cap`, `fov`, `gamma`, `show_fps`
- `std.graphics.*`: `anti_aliasing`, `anisotropic_filtering`
- `std.audio.*`: master volume and headphone/spatial audio modes
- `std.accessibility.*`: subtitles, subtitle size, subtitle color, camera shake, flashes
- `std.controls.*`: mouse sensitivity, invert look, controller enabled, prompt icon style, `rebind_table`
- `std.launcher.*`: `appearance` (system/light/dark), `update_channel`, `problem_report`
- `std.game.*`: `install_location`, `saves_folder`

## 4. Native Control Catalog

Psylaunch defines a fixed catalog of 11 semantic control primitives so every OS renders native widgets with consistent behavior, keyboard focus and screen-reader labels:

| Control Type | Windows (C# Fluent WinForms) | macOS (SwiftUI / AppKit) | Linux (GTK 4 / `libadwaita`) |
| :--- | :--- | :--- | :--- |
| `toggle` | Fluent `ToggleSwitch` card row | `Toggle` in grouped `Section` | `Adw.SwitchRow` |
| `choice` | Non-clipping Fluent `ComboBox` row | `Picker` (`.menu`) + subtitle | `Adw.ComboRow` (full-value factory) |
| `segmented` | Fluent `SegmentedControl` (2-4 options) | `Picker` (`.segmented`) | Linked `Gtk.ToggleButton` row |
| `slider` | Fluent `Slider` + formatted value badge | `Slider` + value label / `Stepper` | `Gtk.Scale` + value label / `Adw.SpinRow` |
| `text` | Validated `TextBox` | `TextField` | `Adw.EntryRow` |
| `secret` | Masked validated `TextBox` | `SecureField` | `Adw.PasswordEntryRow` |
| `color` | Swatch pill + color dialog | `ColorPicker` row | `Gtk.ColorDialogButton` in `Adw.ActionRow` |
| `path_picker` | COM `IFileOpenDialog` + Open in Explorer | `NSOpenPanel` + Show in Finder | Portal-safe `Gtk.FileDialog` + Open Folder |
| `action_row` | Card row + `FluentButton`(s) & status pill | `LabeledContent` + `.bordered` buttons | `Adw.ActionRow` + `Gtk.Button` suffix(es) |
| `rebind_table` | Conflict-swapping key/pad dialog | Native key/pad capture sheet + presets | Key/pad capture rows with presets |
| `ordered_list` | Reorderable toggle list (mods/levels) | Reorderable list + import/remove | `Adw.PreferencesGroup` with move/toggle/import |

## 5. Control Bindings and Game Adapter Protocol

Controls connect to game behavior in two ways:

### In-Process Config Drivers (approx. 85% of settings)

- **`launcher_json`:** Schema-versioned JSON user store with declarative migrations between versions.
- **`ini`:** Comment-preserving INI reader/writer supporting boolean formats (`0`/`1`, `true`/`false`), scaled numbers and automatic mtime reload when in-game menus edit the same file.
- **`launch_plan`:** Maps settings directly to CLI arguments or environment variables passed when launching the game.

### JSON-over-stdio Game Adapter (approx. 15% custom game logic)

Each game ships one cross-platform adapter executable or script invoked as `<game-adapter> --json <hook>`. It can be implemented in Python, C/C++, Rust or any language matching the game's existing tooling. Standard hooks:

- `detect_game`: locate candidate installs outside standard store rules.
- `verify_edition`: check file markers, SHA-256 fingerprints and unsupported/encrypted builds.
- `prepare_install`: run post-unpack patching, mod deployment or static recompilation, streaming structured progress events on stdout.
- `on_setting_changed`: handle side effects such as rewriting Lua profiles or installing controller prompt packs.
- `run_action`: execute button actions defined in `action_row` controls.
- `build_launch_plan`: return `{ executable, args, cwd, env, preflightWarnings }`.

All adapter invocations run without shell interpolation, enforce configurable timeouts, keep secrets out of logs and surface structured user-facing errors.

## 6. Unified UI Anatomy

Following Brain Tumbler's landing-page hierarchy:

1. **Home / Landing View:**
   - **Hero Banner:** app icon, eyebrow label (game title and year), bold launcher name, version pill, status subtitle and top-right overflow menu (*What's New*, *Report a Problem*, *Open Game Folder*, *About*).
   - **Non-blocking Update `InfoBar`:** shown above Launch only when a newer release exists (*What's New* and *Install & Restart* or *Open Release Page*).
   - **Primary `Launch` Button:** full-width accent button with default Enter shortcut and process-monitoring state machine (`Launch` -> `Starting...` -> locked `Running` until exit).
   - **Quick-Action Rows:** capability-driven cards (for example *Join a Game* with optional live PsyNet player-count badge, *Host a Game*, *Mods*, *Settings*).
   - **Game Copy Footer:** verified edition/location plus *Choose Game* / *Install Game* action.
   - **Headless `--play` flag:** bypasses the window so Steam and Steam Deck Gaming Mode can launch straight into the game.
2. **Settings & Feature Tabs:**
   - Native sidebar / split view for **Home**, categorized **Settings** and optional **Feature Tabs** (*Hosting*, *Multiplayer*, *Mods*, *Cut Content*).
   - **Automatic Settings Search:** ranked instant search built automatically from the active platform's resolved `launcher.json` schema and keywords in `strings.json`.
   - **Per-Page *Restore Defaults*:** generated automatically for every schema-driven page.

## 7. Installation, Preparation and Self-Updating

- **Multi-Store Game Finder:** declarative locator rules searching native installs, Steam and GOG on Windows; Steam, CrossOver, Whisky, Heroic and Wine on macOS; Steam, Heroic, Lutris, Bottles and Wine prefixes on Linux (with Flatpak portal persistence for external drives).
- **GOG Offline Backup Installer Extraction:** drag-and-drop and picker UI validating `setup_*.exe` and multi-part `.bin` files. Uses silent GOG unpacking on Windows and `innoextract`/`unar` on macOS and Linux into user-writable folders (`%LOCALAPPDATA%` / `~/Games`).
- **First-Run Preparation / Recomp Modal:** standard progress dialog (*Hide*, *Cancel*, diagnostic log export) driven by streaming `prepare_install` events.
- **Transactional Self-Updater:** GitHub Releases client with strict HTTPS host allowlisting, `stable`/`prerelease` channels, filtering of single-OS CI test tags, SHA-256 verification and atomic install with startup-crash rollback across Windows, macOS (`/Applications` swap plus translocation guidance) and Linux (`~/.local` swap, with release-page fallback for `/usr` and managed Flatpaks).
- **Redacted Problem Reports:** consistent diagnostic bundle stripping usernames, local home paths, IP addresses and secrets across all three OSes.

## 8. Optional PsyNet Multiplayer Integration

The `psy*` ecosystem is intentionally split across three focused repositories:

- **[psynet-server](https://github.com/coreydwillis/psynet-server):** server-only daemon providing the directory, encrypted `PSYRELAY1` UDP relay, STUN, admin CLI, and wire protocol specification. Games are isolated by `game_id` (`psychonauts`, `dcote`, etc.).
- **Psylaunch (`coreydwillis/Psylaunch`):** out-of-process native desktop launcher framework, owning pre-launch multiplayer UX (`in_game_lobby` Home badge and Hosting tab, `launcher_room_browser` public room browser, custom URI scheme / Discord Join IPC handoff, and standardized `psynet-session.json` / `psynet-status.json` handoff files).
- **`psynet-ui` (`coreydwillis/psynet-ui`):** in-process C/C++ in-game multiplayer overlay and `PSYRELAY1` client framework (C ABI + C++ wrapper targeting D3D9, OpenGL 2.1+, and Metal/Cocoa). It provides the in-game Status Banner/Toasts, Quick Menu, Room Browser, Chat/Console, Roster, Password Prompt, Copy-Invite, Steam Deck On-Screen Keyboard, controller/keyboard glyph hints, and `ModeHudPanel`, consuming the `psynet-session.json` / `psynet-status.json` handoff written by Psylaunch.

Within Psylaunch:

- **Opt-Out (`multiplayer.enabled: false`):** completely dormant (zero sockets, polling or multiplayer UI).
- **Shared Client Layer:** server resolution (`env` override -> remote `psynet.txt` pointer -> fallback `host:port`), `PSYRELAY1|LIST3|<game_id>` and `LIST_CHALLENGE` handling, adaptive `10s`/`30s` polling, `CODE@server` invite parsing, custom URI scheme / Discord Join IPC for cold and running game processes, and secret scrubbing (room passwords kept in memory or OS keychain, never written to logs or exported JSON).
- **Theme Tokens and Session Handoff:** see [psynet-handoff.md](psynet-handoff.md) for the shared `core/theme_tokens.json` schema, `product.theme` per-game overrides, and `psynet-session.json` / `psynet-status.json` IPC file contracts.
- **Two Selectable UI Modes:**
  - `in_game_lobby` (Brain Tumbler pattern): live player-count badge on Home plus a schema-driven *Hosting* tab consuming `hosting-options.json` (modes, worlds, mode-filtered rules, JSON import/export).
  - `launcher_room_browser` (DCotE pattern): built-in *Public Games* room list plus quick Host/Join controls directly in the launcher.

## 9. Consumer Packaging and Update Delivery

- Psylaunch publishes immutable tagged releases (`vX.Y.Z`) containing a deterministic source/schema bundle and `SHA256SUMS`.
- Consumers commit `psylaunch.lock.json`:
  ```json
  {
    "schemaVersion": 1,
    "repo": "coreydwillis/Psylaunch",
    "version": "0.1.0",
    "commit": "<full-git-sha>",
    "sha256": "<tarball-sha256>"
  }
  ```
- At build time, `tools/psylaunch_fetch.py` fetches the release archive, checks its SHA-256 before extraction and feeds it into the game's native `.exe`, `.app`/`.dmg`, `.tar.xz` and `.flatpak` builds.
- Local development uses `PSYLAUNCH_PATH=../Psylaunch` to test framework changes before releasing.
- Tagged releases trigger an automated workflow in consumer repos that opens a reviewable draft PR updating `psylaunch.lock.json` with the changelog and 3-OS UI diff.

## 10. 5-Gate Cross-OS Parity & CI Pipeline

1. **Gate 1 (Schema & Drift Lint):** fast offline validator checking `launcher.json`, `strings.json` (no inline UI strings), bounds/defaults/migrations and mandatory `platformReason` values on OS-restricted items.
2. **Gate 2 (3-OS Headless UI-Tree Diff):** runs `--demo <dir> --dump-ui-tree <out.json>` on `windows-latest`, `macos-latest` and `ubuntu-latest`, diffing tab order, section headers, control IDs, resolved labels, enabled/visible state, formatted values, keyboard tab order and accessibility labels.
3. **Gate 3 (Behavioral, Search & Launch-Plan Contract Tests):** shared golden fixtures verifying identical INI/JSON persistence, settings migrations, top-12 search rankings, `LaunchPlan` outputs and local `psynet_server` protocol flows.
4. **Gate 4 (3-OS Visual Snapshot & DPI/Clipping Gate):** captures Light and Dark mode screenshots on all three OSes (including Windows `100%`, `150%` and `200%` DPI scaling and long-string stress fixtures), asserting zero truncation or overlap and publishing a side-by-side comparison summary.
5. **Gate 5 (Consumer Canary Matrix):** validates Psylaunch PRs against pinned `brain-tumbler` and `DCotE-Launcher` manifests before cutting a release.

## 11. Planned Repository Layout

```text
schemas/             JSON Schemas for launcher.json, strings.json, hosting-options.json, psylaunch.lock.json
core/                Shared specs, std.* catalog definitions, golden contract fixtures
platforms/
  windows/           C# WinForms + DPI-scaled Fluent 2 shell and tests
  macos/             Swift package (SwiftUI/AppKit shell + LauncherCore) and tests
  linux/             Python 3 + GTK 4 / libadwaita shell, core modules and tests
demo-game/           Zero-copyright stand-in game manifest, strings, assets and mock adapter
tools/               Gate 1 linter, docs generator, UI-tree differ, release bundler, psylaunch_fetch.py
packaging/           Consumer templates for .exe, .dmg, .tar.xz and Flatpak/Flathub
tests/               Cross-OS parity fixtures and local psynet_server integration tests
docs/                Architecture, migration guides and generated platform-difference tables
```
