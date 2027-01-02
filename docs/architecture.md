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
- `std.controls.*`: mouse sensitivity, invert look, controller enabled, prompt icon style, `rebind_table`, `controller_diagram`, `controller_status`, `controller_rumble`, `stick_deadzone`, `stick_sensitivity`, `stick_curve`, `controller_gyro_mode`, `controller_gyro_sensitivity`, `controller_gyro_invert`, `controller_touchpad_mode`, `controller_touchpad_left`, `controller_touchpad_right`, `controller_weapon_wheel`, `radial_wheel_preview` (see [controller-support.md](controller-support.md))
- `std.launcher.*`: `appearance` (system/light/dark), `update_channel`, `problem_report`
- `std.game.*`: `install_location`, `saves_folder`

## 4. Native Control Catalog

Psylaunch defines a fixed catalog of 16 semantic control primitives so every OS renders native widgets with consistent behavior, keyboard focus and screen-reader labels:

| Control Type | Windows (C# Fluent WinForms) | macOS (SwiftUI / AppKit) | Linux (GTK 4 / `libadwaita`) |
| :--- | :--- | :--- | :--- |
| `toggle` | Fluent `ToggleSwitch` card row | `Toggle` in grouped `Section` | `Adw.SwitchRow` |
| `choice` | Non-clipping Fluent `ComboBox` row | `Picker` (`.menu`) + subtitle | `Adw.ComboRow` (full-value factory) |
| `segmented` | Fluent `SegmentedControl` (2-4 options) | `Picker` (`.segmented`) | Linked `Gtk.ToggleButton` row |
| `slider` | Fluent `Slider` + formatted value badge | `Slider` + value label / `Stepper` | `Gtk.Scale` + value label / `Adw.SpinRow` |
| `number` | Numeric `FluentTextBox` clamped to `[min, max]` | Numeric `TextField` clamped to `[min, max]` | `Adw.SpinRow` / clamped numeric input |
| `text` | Validated `TextBox` | `TextField` | `Adw.EntryRow` |
| `secret` | Masked validated `TextBox` | `SecureField` | `Adw.PasswordEntryRow` |
| `color` | Swatch pill + color dialog | `ColorPicker` row | `Gtk.ColorDialogButton` in `Adw.ActionRow` |
| `path_picker` | COM `IFileOpenDialog` + Open in Explorer | `NSOpenPanel` + Show in Finder | Portal-safe `Gtk.FileDialog` + Open Folder |
| `info_row` | Card row with right-aligned read-only label | `LabeledContent` with secondary text | Focusable `Adw.ActionRow` with value suffix |
| `subtitle_preview` | Double-buffered `SubtitlePreviewControl` panel | SwiftUI `SubtitlePreviewRow` | Cairo + `PangoCairo` `Gtk.DrawingArea` |
| `radial_wheel_preview` | Double-buffered `RadialWheelPreviewControl` panel | SwiftUI Canvas `RadialWheelPreviewRow` | Cairo + `PangoCairo` `Gtk.DrawingArea` |
| `action_row` | Card row + `FluentButton`(s) & status pill | `LabeledContent` + `.bordered` buttons | `Adw.ActionRow` + `Gtk.Button` suffix(es) |
| `rebind_table` | Conflict-swapping key/pad dialog | Native key/pad capture sheet + presets | Key/pad capture rows with presets |
| `ordered_list` | Reorderable toggle list with optional subtitle/warning | Reorderable list with subtitle/warning metadata | `Adw.PreferencesGroup` with move/toggle and subtitle/warning |
| `controller_diagram` | Interactive GDI+ Xbox / PlayStation / Nintendo diagram | SwiftUI Canvas Xbox / PlayStation / Nintendo diagram | Cairo Xbox / PlayStation / Nintendo diagram |

## 5. Control Bindings and Game Adapter Protocol

Controls connect to game behavior in two ways (and any control may specify `bindByPlatform` to pick different bindings per OS):

### In-Process Config Drivers (approx. 85% of settings)

- **`launcher_json`:** Schema-versioned JSON user store with declarative migrations between versions.
- **`ini`:** Comment-preserving INI reader/writer supporting sectionless flat files (`section: ""`), `base: "game_dir"` or `"data_dir"`, boolean formats (`0`/`1`, `true`/`false`), `invert: true`, scaled numbers (`scaled_int`, `scaled_float`) and automatic mtime reload when in-game menus edit the same file.
- **`launch_plan`:** Maps settings directly to CLI arguments or environment variables passed when launching the game.
- **Built-in actions:** `action_row` supports `open_link` (with `linkKey` referencing an `https://` entry in `product.links`) alongside `open_game_folder`, `open_saves_folder`, `open_logs_folder`, `open_data_folder`, `generate_problem_report` and `check_for_updates`.

### JSON-over-stdio Game Adapter (approx. 15% custom game logic)

Each game ships one cross-platform adapter executable or script invoked as `<game-adapter> --json <hook>`. It can be implemented in Python, C/C++, Rust or any language matching the game's existing tooling. Standard hooks:

- `detect_game`: locate candidate installs outside standard store rules.
- `verify_edition`: check file markers, SHA-256 fingerprints and unsupported/encrypted builds.
- `prepare_install`: run post-unpack patching, mod deployment or static recompilation, streaming structured progress events on stdout.
- `read_settings`: return initial/refreshed values for `adapter_managed` controls (such as live status readouts or mod load orders with `subtitle`/`warning` metadata).
- `on_setting_changed`: handle side effects such as rewriting Lua profiles or installing controller prompt packs. Supports `refreshSettings: true` to reload all stores and UI state.
- `run_action`: execute button actions defined in `action_row` controls. Supports `refreshSettings: true` to reload all stores and UI state.
- `list_prompt_packs`: return available controller prompt icon packs for `std.controls.prompt_icons`.
- `list_local_rooms`: return LAN/local rooms merged into the room browser.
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
- **First-Run Preparation / Recomp Modal:** standard progress dialog (*Hide*, *Cancel*, diagnostic log export) driven by streaming `prepare_install` events. Games can opt out of mid-run cancellation or hiding via `capabilities.installer.supportsCancel` / `supportsHide`, and terminal `done` events may return a validated `gameDir` (or `installedGameDir`), completion `message`, and `refreshSettings` flag.
- **Transactional Self-Updater:** GitHub Releases client with strict HTTPS host allowlisting, `stable`/`prerelease` channels (defaulting to `prerelease` when `product.version` includes `-alpha`, `-beta`, or `-rc`), optional `api.github.com`-scoped GitHub auth (`PSYLAUNCH_GITHUB_TOKEN` / `GH_TOKEN` / `GITHUB_TOKEN` / `gh auth token`), filtering of single-OS CI test tags, SHA-256 verification and atomic install with startup-crash rollback across Windows, macOS (`/Applications` swap plus translocation guidance) and Linux (`~/.local` swap, with release-page fallback for `/usr` and managed Flatpaks).
- **Redacted Logging & Problem Reports:** built-in rotating `launcher.log` and `crash.log` in `dataDir` with unhandled exception hooks (`open_logs_folder` / `open_data_folder` actions), plus a diagnostic bundle stripping usernames, local home paths, IP addresses and secrets across all three OSes.

## 8. Optional PsyNet Multiplayer Integration

The `psy*` ecosystem is intentionally split across three focused repositories:

- **[psynet-server](https://github.com/coreydwillis/psynet-server):** server-only daemon providing the directory, encrypted `PSYRELAY1` UDP relay, STUN, admin CLI, and wire protocol specification. Games are isolated by `game_id` (`psychonauts`, `dcote`, etc.).
- **Psylaunch (`coreydwillis/Psylaunch`):** out-of-process native desktop launcher framework, owning pre-launch multiplayer UX (`in_game_lobby` Home badge and Hosting tab, `launcher_room_browser` public room browser, custom URI scheme / Discord Join IPC handoff, and standardized `psynet-session.json` / `psynet-status.json` handoff files).
- **`psynet-ui` (`coreydwillis/psynet-ui`):** in-process C/C++ in-game overlay framework (C ABI + C++ wrapper, targeting D3D9, OpenGL 2.1+, and Metal/Cocoa). Its core library provides panels, HUD, radial wheel, chat/console UI, on-screen keyboard, controller/keyboard hints, accessibility, and theming with zero sockets, consuming the `psynet-session.json` / `psynet-status.json` handoff written by Psylaunch. An optional `psynet_directory` library (tracked in [coreydwillis/psynet-ui#44](https://github.com/coreydwillis/psynet-ui/issues/44)) will handle in-game `LIST3` + `LIST_CHALLENGE`, `LOOKUP3`, `PING`, and `MENU` / `MENU_LEAVE`. Joining, `PSYRELAY1` relay traffic, encryption, chat delivery, LAN discovery, and game sync stay in each game (see [coreydwillis/psynet-ui#9](https://github.com/coreydwillis/psynet-ui/issues/9)).

Within Psylaunch:

- **Opt-Out (`multiplayer.enabled: false`):** completely dormant (zero sockets, polling or multiplayer UI).
- **Shared Client Layer:** server resolution (`env` override -> persisted `psynet.listingServer` override -> `psynet.txt` pointer -> `serverListUrl` -> fallback `defaultServer`), adaptive `10s`/`30s` pre-launch directory polling (matching the shared `tests/golden/psynet_protocol.json` fixture), `CODE@server` invite parsing, custom URI scheme / Discord Join IPC for cold and running game processes, and secret scrubbing (room passwords kept in memory or OS keychain, never written to logs or exported JSON). In-game room listing, lookup, ping, and menu presence are owned by `psynet_directory` ([coreydwillis/psynet-ui#44](https://github.com/coreydwillis/psynet-ui/issues/44)), not reimplemented per game.
- **Theme Tokens and Session Handoff:** see [psynet-handoff.md](psynet-handoff.md) for the shared `core/theme_tokens.json` schema, `product.theme` per-game overrides, and `psynet-session.json` / `psynet-status.json` IPC file contracts.
- **Two Selectable UI Modes:**
  - `in_game_lobby` (Brain Tumbler pattern): live player-count badge on Home plus a schema-driven *Hosting* tab consuming `hosting-options.json` (modes, worlds, mode-filtered rules, JSON import/export). Extended `hosting-options.json` supports `sessionFields` (toggling room name, visibility, room code, password, port, save slot, and `defaultPort`), `group.useModeTitle`, `mode.worldVisibleWhen` (`{ rule, equals }`), and `rule.modeDefaults`. Room codes automatically hide when visibility is `local`.
  - `launcher_room_browser` (DCotE pattern): built-in *Public Games* room list with *All* / *Online* / *Local (LAN)* filters, Online/LAN row badges, a collapsible *Advanced* listing server override (`psynet.listingServer`), quick Host/Join controls, and a direct-join bar (`CODE@host:port`, `host:port`, or bare `CODE`) directly in the launcher.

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
tests/               Cross-OS parity fixtures (including mock-brain-tumbler and mock-dcote) and local psynet_server integration tests
docs/                Architecture, migration guides and generated platform-difference tables
```

## Simple Mode (`capabilities.simpleMode`)

Consumers may opt into a framework-level **Simple Mode** (KISS) header toggle by declaring:

```json
"capabilities": {
  "simpleMode": {
    "enabled": true,
    "default": false,
    "hiddenTabs": ["graphics", "reshade", "compatibility", "cheats", "mods"],
    "hiddenControls": []
  }
}
```

When enabled, all three native shells render a compact header toggle localized via `ui.simple_mode.label` and `ui.simple_mode.tooltip`, persisting the state under `ui.simpleMode` in `settings.json`. Activating Simple Mode hides tabs listed in `hiddenTabs` and controls listed in `hiddenControls` (including hosting controls, settings search results, controller `page_prev`/`page_next` navigation, and canonical `--dump-ui-tree` output) without clearing or modifying any saved values. If the active tab becomes hidden, the shell switches to the first remaining visible tab (or Home).

## Streaming Self-Updater and Flatpak Updates

- **Streaming Downloads:** All three cores stream release assets directly to a `.part` file on disk in 64 KiB chunks with a 60s per-read timeout, a configurable `maxAssetBytes` cap (default 256 MiB), live progress callbacks, and immediate cancellation with partial-file cleanup. Asset sizes and SHA-256 digests are verified before atomic rename.
- **ETag, Rate-Limit, and Dismiss Persistence:** `LauncherState` persists `updateEtag`, `updateRateLimitResetUtc`, and `dismissedUpdateTag`. Update checks send `If-None-Match` when a matching `releases-cache.json` exists, reuse cached releases on `304 Not Modified`, back off during GitHub `403`/`429` rate-limit windows, and suppress quiet banners for dismissed versions until a manual check runs.
- **Running-Game Guard:** All three shells block self-update actions while a game is starting or running (re-checking immediately before applying the swap or handoff).
- **Windows Zero-PowerShell Handoff:** Windows supports `windowsInstallerKind` (`auto`, `inno`, `psylaunch_setup`, `portable_zip`, `portable_exe`) with a pure-C# safe PKZIP extractor (using `DeflateStream` only). Out-of-process updates copy the launcher executable into `dataDir/updates/psylaunch-updater-*.exe` and invoke `--apply-update-plan <planPath>` with no PowerShell script or `-ExecutionPolicy Bypass`.
- **macOS and Linux Watchdog Rollback:** macOS copies bundles via `/usr/bin/ditto`, strips `com.apple.quarantine`, checks `CFBundleIdentifier`, `CFBundleShortVersionString`, and `codesign --verify --deep --strict`, and swaps atomically via `renamex_np` (`RENAME_SWAP`). Both macOS and Linux spawn a detached POSIX `/bin/sh` watchdog (passing all paths as positional arguments) that restores the backup bundle/folder and records `update-failed-version.txt` if the new build fails to create its `PSYLAUNCH_UPDATE_STARTED` confirmation file before the deadline.
- **Linux Flatpak Self-Update:** Sandboxed Flatpak installs report `mode: "flatpak_portal"` and perform in-app updates via `org.freedesktop.portal.Flatpak` (`CreateUpdateMonitor`, `Update`, progress reporting, cancellation, and `Spawn` restart) without leaving the sandbox.

## Adapter Lifecycle Hooks, Launch Controls, and Cross-Session Tracking

- **Optional Hook Discovery (`adapter.hooks`):** Consumers may declare supported hooks in `launcher.json` under `adapter.hooks` (all 13 standard hook names). All three adapter runners provide `invoke_optional` / `invokeOptional` / `InvokeOptional`, which skip undeclared hooks and cache `unknown_hook`, `unsupported_hook`, or `not_implemented` responses so older adapters keep working without extra round trips.
- **New Lifecycle Hooks:**
  - `on_game_launched`: notified asynchronously after the game process starts with `{ pid, launchMode, executable }`.
  - `on_game_exited`: notified asynchronously when an owned game process exits with `{ pid, exitCode, launchMode, durationMs }`. Returning `refreshSettings: true` reloads all stores; returning `failureMessage` or omitting `suppressExitWarning` on a non-zero exit displays localized status feedback (`ui.launch.exited_failed` / `ui.launch.exited_nonzero`).
  - `check_game_running`: optional adapter fallback for cross-session running-game detection.
  - `diagnose`: optional hook invoked during problem report generation (`== Adapter Diagnostics ==`), filtered for sensitive keys and passed through standard redaction rules.
- **Launch Plan Enhancements:** `build_launch_plan` now supports `unsetEnv` (keys removed from the child environment before applying `env` and `secretEnv`) and `gamescope` configuration on Linux (wrapping the launch command with `gamescope` when available and not already inside a gamescope session, placing `innerEnv` after `-- env`). Secret values are checked across both `unsetEnv` and `gamescope` fields. On macOS (and cross-platform core helpers), `.app` bundle executables are resolved safely via `Info.plist` `CFBundleExecutable` with traversal protection.
- **Process-Tree Cancellation:** Canceling `prepare_install` or timed-out adapter hooks terminates the full child process tree (POSIX process group `SIGTERM`/`SIGKILL` on Linux, recursive `/bin/ps` descendant kill on macOS, Win32 Job Object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` plus Toolhelp32 / Linux `/proc` fallback on Windows).
- **Pre-Launch Rebuild Gate (`capabilities.recomp.prepareBeforeLaunch`):** When enabled with optional `stampFile` and `watchFiles`, all three shells compare the current file fingerprint and product version before launching, automatically running `prepare_recomp` with `payload: { reason: "pre_launch", launchMode }` and recording the stamp on success before resuming launch.
- **Cross-Session Running-Game Detection and CLI Flags:** All three shells guard Launch and self-update actions against externally running games using POSIX `flock` (`running-game.lock`) + throttled `/proc` scan on Linux, `running-game.json` + `NSRunningApplication` bundle checks on macOS, and `running-game.json` + process module checks on Windows (strictly skipped in `--demo`, `--snapshot`, and `--dump-ui-tree` modes). CLI entrypoints support single-instance `--play` (`play-instance.lock`), `--launch-mode`, `--host`, and `--join`.

## Generic Windows Setup and Uninstall Template

- `packaging/windows/setup/` provides a reusable, manifest-driven WinForms installer (`SetupConfig.cs`, `Installer.cs`, `SetupForm.cs`, `Program.cs`) compiled with .NET Framework 4 `csc.exe` (C# 7.3, `/warnaserror+`, `/define:PSYLAUNCH_SETUP`). It reuses `MiniJson.cs`, `Theme.cs`, and `FolderPicker.cs` with zero game-specific strings; all visible copy is loaded from embedded `setup-config.json` (`ui.setup.*` merged from `core/std_controls.json` and consumer `strings.json`).
- `Installer.cs` enforces `[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`, holds parent folders open without `FILE_SHARE_DELETE` (`FolderLock`) to refuse symlinks/junctions, writes files atomically, clears Zone.Identifier marks, extracts embedded `payload.zip` via a pure-C# Stored/Deflate reader (rejecting zip-slip, reserved device names, duplicate entries, and payloads above 512 MiB), removes dropped files across upgrades, manages Start Menu/Desktop shortcuts via `WScript.Shell` reflection, registers `HKCU` Uninstall metadata and URI schemes, and removes only manifest-tracked files on uninstall while preserving user data.
- `packaging/windows/package_windows.ps1` builds both the portable folder and `<productId>-<version>-windows-<Arch>-setup.exe` plus `.sha256` (controlled by `-BuildSetup` and `-SetupExeName`). Supported CLI flags include `/install`, `/uninstall`, `/silent`, `/verysilent`, `/dir=`, `/waitpid=`, `/open`, `/keepshortcuts`, `/nodesktop`, `/nostartmenu`, `/fromtemp`, `/theme=`, and `/snapshot=`.

## Collapsible Sections, Gyro Calibration, and Radial Wheel Preview

- **Collapsible Settings Sections:** Sections in `launcher.json` support `"collapsible": true` and `"defaultCollapsed": true` (rejected by `lint_manifest.py` if `defaultCollapsed` is `true` without `collapsible: true`). Linux renders `Adw.ExpanderRow`, macOS renders `DisclosureGroup`, and Windows renders `CollapsibleSectionHeader` (in `Controls.cs` so standalone setup builds stay clean). Settings Search jumps automatically expand the target section before focusing the control. Gamepad `select` toggles the focused collapsible header. During `--dump-ui-tree` and `VerifyLayout`, shells temporarily expand all collapsible sections to emit contiguous `tabOrder` values and check child layout, then restore the collapsed state.
- **Continuous Gyro Resting-Bias Re-Learning and IMU Parsing (Consumer-Callable Core API):** All three cores expose Sony (`parse_sony_imu` / `ControllerImuParser.parseSonyImu` / `ControllerHid.TryParseSonyImu` for DS4 USB `0x01`, DS4 BT `0x11`, DualSense USB `0x01`, DualSense BT `0x31`) and Nintendo Switch Pro (`0x30`) IMU parsers alongside `GyroMotionProcessor` (`16.4` counts/dps) and `RadialWheelSelector` as shared, golden-tested reference helpers for game runtimes and adapters to consume. The pre-launch launcher shells themselves do not drive in-game aim; they persist and pass the configured gyro, touchpad, and weapon-wheel settings to the game. Motion-based calibration ignores steady-motion turns, re-learns a shifted resting bias after 6 consecutive steady samples (delta <= `2.0 dps`, resting magnitude <= `6.0 dps`), and applies a `0.8 dps` deadzone so slow drift never leaks into camera integration.
- **Gamepad Modal Cancel and Post-Capture Sync:** All three rebind dialogs wrap status banners and action labels without clipping, poll gamepads during both keyboard and gamepad capture slots, and cancel keyboard capture on `is_cancel_input` / `isCancelInput` / `IsCancelInput` (`GamepadSelect`, `GamepadEast` on Xbox/PS or Nintendo south-confirm, or `GamepadSouth` on Nintendo east-confirm). When capture ends, shells call `sync_held_buttons` / `syncHeldButtons` / `SyncHeldButtons` before clearing the capture guard so held buttons never fire a stray navigation event. `ControllerNavProcessor` also maps `select` to `back`.
- **Radial Wheel Preview and Theme Tokens:** `radial_wheel_preview` links to a weapon-wheel binding control via `bindingControlId` (falling back to `linkKey`) and renders an 8-sector dark charcoal ring (or localized `ui.radial_preview.off` when disabled) backed by the optional `radialWheel` schema block in `core/theme_tokens.json` and contrast checks in `tools/check_theme_tokens.py`.

## Discovery, Onboarding, Legacy Migration, and Snapshots

- **Expanded Game Discovery:** `capabilities.installer.locators` now supports wildcard glob patterns (`*` and `?`), bounded breadth-first search (`maxDepth` `0..8`, capped at 2000 visited directories while skipping symlinks), `skipDirs` (merged with built-in OS/dev skip names), `$REMOVABLE` and `$DRIVE_C` drive expansion (`scanRemovableMedia` / `allowRemovable`, including Steam Deck SD card mounts `/run/media/mmcblk0p1`, `/Volumes/*`, and Windows removable drives), and declarative Windows Registry locators (`hive`, `key`, `value`, `view`: `auto`/`registry32`/`registry64`, `kind`: `path`/`uninstall`/`app_paths`, `stripFilename`). Built-in `steamAppId` and `gogGameIds` registry lookups preserve `"steam"` and `"gog"` source labels. File marker and `sha256` edition verification fall back to case-insensitive contained segment matching while rejecting symlinks/reparse points.
- **Document Portal Path Display:** `display_game_path` (Linux, macOS, Windows) formats paths for live display without changing canonical paths used on disk. On Linux Flatpak installs, it walks parent directories inside `/run/user/<uid>/doc/<id>` and reads the `user.document-portal.host-path` extended attribute when available so users see their real host path in the Home footer, `choose_game_folder` pickers, onboarding rows, and Choose Game dialog. In `--demo`, `--snapshot`, and `--dump-ui-tree` modes, `<GAME_DIR>` placeholders stay intact.
- **GOG Auto-Discovery and Bundled Extraction:** `discover_gog_installers` scans `Downloads` (plus one subdirectory level), `Desktop`, and `Documents` for matching `setup_*.exe` backup installers. `find_extractor_tool` prefers `PSYLAUNCH_TOOLS_DIR`, app-bundled `tools/`, Flatpak `/app/lib/recomp-tools/usr/bin`, and Homebrew before falling back to `PATH`. `extract_gog_installer` enforces disk-space checks (`requiredBytes` or `2.2x` total installer size), streams extraction progress callbacks, and cancels cleanly by terminating the child process tree and throwing `InstallerCanceledError` / `InstallerCanceledException`.
- **First-Run Onboarding, Multi-Install Switcher, and Dual Runtimes:** In live mode when game files are missing, all three Home views render an onboarding card (`ui.onboarding.*`) with detected copies, detected GOG offline installers, Choose Folder, Choose Installer (when enabled), and Scan Again. Clicking Choose Game on any OS opens one shared dialog that merges `LauncherState.knownInstalls` (preserving non-`"native"` sources across `setGameDir`), freshly discovered installs, detected GOG installers, and a `ui.onboarding.runtime_label` selector when `capabilities.installer.runtimes` has two or more platform-matching options. The selected runtime persists in `LauncherState.preferredRuntime` and is sent to `build_launch_plan` as `payload.runtime`.
- **Corrupt JSON Recovery:** `RuntimeSession` opens `JsonStoreDriver` with `recoverCorrupt = true`. Invalid JSON or non-object root files are copied to a `.corrupt-*.bak` backup beside the original file, reset to defaults, and reported via `ui.settings.recovered_corrupt`. Valid JSON with a future `schemaVersion` still raises a hard error so newer user configs are never wiped. Direct callers keep the strict `recoverCorrupt = false` default.
- **Expanded INI Bases and Registry Config Driver:** `ini` bindings support `game_dir`, `data_dir`, `documents`, `appdata_roaming`, `appdata_local`, `user_config`, and `saved_games` (resolved via injectable `userDirs` in tests). A new `registry` binding driver (`hive`, `key`, `value`, `valueType`: `string`/`dword`/`bool_dword`, `view`: `default`/`registry32`/`registry64`) reads and writes Win32 `HKCU` on Windows via reflection (keeping `Core/*.cs` on `System.dll` and `System.Core.dll` only) and persists to `dataDir/registry-store.json` on Linux, macOS, and offline tests. `HKLM` writes are rejected, and `lint_manifest.py` blocks `secret` controls bound to `driver: "registry"`.
- **One-Time Legacy Config Import:** The optional `import_legacy_config` adapter hook runs automatically on startup (and again after `setGameDir`) until `LauncherState.legacyConfigImported` becomes `true`. Adapters may return `{ deferUntilGameDir: true }` when game files are not ready yet. Imported settings are applied across `launcher_json`, `ini`, `registry`, and `launch_plan` bindings (skipping `secret` controls) and reported via `ui.settings.legacy_imported` or the adapter's `message`.
- **Save and Config Snapshots:** `capabilities.snapshots` (`enabled`, `maxSnapshots`, `includeLauncherSettings`, `targets[]`) drives `SnapshotManager` (`snapshots.py`, `Snapshots.swift`, `Snapshots.cs`). Snapshots store files inside `dataDir/snapshots/<id>/files/` with per-entry `isFile` flags and SHA-256 digests, reject symlinks and path traversal, verify every digest before restoring through a rollback staging directory, reload all config stores after restore, and prune older backups beyond `maxSnapshots`. All three shells handle `builtinAction: "create_snapshot"` and `"manage_snapshots"` (also exposed via the `std.game.snapshots` catalog entry).

## Rich Mod Manager, Staged Add-On Installer, and Multiplayer Mod Suspension

- **Manifest Opt-In:** `capabilities.mods` supports `modsDir` (default `"mods"`), `allowZipImport` (default `false`), `suspendInMultiplayer` (default `false`), and `maxZipBytes` (1 MiB to 2 GiB, default 512 MiB). Individual `ordered_list` controls opt into rich UI with `detailsPane`, `showConflicts`, and `allowZipDrop` (linting requires `allowZipDrop: true` to pair with `capabilities.mods.allowZipImport: true`). Existing manifests that do not opt in render the unchanged compact list.
- **Mod Discovery and Conflict Analysis:** `addons.py`, `Addons.swift`, and `Addons.cs` scan `modsDir` without following symlinks/reparse points, read optional `mod.json` metadata (`name`, `version`, `author`, `description`, `thumbnail`), validate thumbnails via `is_safe_mod_thumbnail`, and compute case-insensitive file-overlap summaries via `compute_mod_conflicts` (index 0 in load order is highest priority and wins overlaps).
- **Safe .zip Mod Import:** `import_mod_zip` requires `capabilities.mods.allowZipImport: true`, checks free disk space (`2.2x` uncompressed size), strips a single shared top-level wrapper folder case-insensitively, rejects encrypted entries, Unix symlinks, ZIP64 markers, traversal paths, reserved Windows device names, duplicate normalized paths, and size mismatches, extracts into a hidden staging directory, and renames atomically into `modsDir`. `SelfUpdater.SafeExtractZipArchive` on Windows shares the same ZIP hardening rules.
- **Transactional Staged Add-On Installer:** `StagedAddonInstaller` installs game-directory add-ons under `dataDir/addons/installed/<id>/` with pre-write SHA-256 backups of overwritten files, conflict detection against already installed add-ons, strict `manifest.json` (`fileCount == entries.count`) checks, and a durable `dataDir/addons/journal.json` written before modifying `gameDir`. All three shells run `recover_interrupted_addon` on startup (when `journal.json` exists and no game is running externally) and delete `journal.json` only after commit or rollback completes.
- **Crash-Safe Multiplayer Mod Suspension:** When `capabilities.mods.suspendInMultiplayer` is `true` and launching in `multiplayer_host` or `multiplayer_join`, all three GUI shells and headless `--play` runners persist enabled mod IDs atomically to `dataDir/mp-mod-suspension.json` before disabling them and before calling `assemble_launch_plan`. Any launch abort, spawn failure, game exit, or next startup (when no game is running externally) restores the saved mod states and deletes `mp-mod-suspension.json` only after saving succeeds.

## Controller Priority, SDL Mapping Injection, and Combined Multiplayer Networking

- **Preferred Controller Selection and Hotplug:** All three cores provide `is_steam_virtual_pad` and `choose_preferred_controller` (`ControllerNavProcessor` in Swift and C#), ranking external PlayStation and Nintendo controllers (priority 3) and external Xbox controllers (priority 2) ahead of Steam Deck and Valve virtual pads (priority 1, vendor `0x28DE` or matching Valve/Steam virtual names). Linux `LinuxPadPoller` scans `/dev/input/js0..js15` periodically even while another device is open and reopens vanished or recycled device nodes; macOS schedules its gamepad timer in `.common` RunLoop mode so polling keeps running inside modal alerts; Windows `GamepadPoller` polls both XInput and HID together rather than returning early on XInput.
- **Adapter Controller Context and SDL Mapping Injection:** All three cores attach a `"controller"` object (`connected`, `family`, `deviceName`, `activePromptStyle`) to `list_prompt_packs`, `on_setting_changed`, `run_action`, and `build_launch_plan` payloads. When `capabilities.controller.injectSdlGamecontrollerConfig` is `true`, `assemble_launch_plan` merges curated DualShock 4, DualSense, Switch Pro, and Xbox entries into `env["SDL_GAMECONTROLLERCONFIG"]` while deduplicating by lowercase GUID prefix. Setting `capabilities.controller.sdlSwapAbxySetting` links a boolean control ID that toggles Switch Pro A/B and X/Y button swapping in the generated mapping.
- **Combined Multiplayer Tab and LAN Address Display:** `capabilities.multiplayer.uiMode` accepts `"combined"` and tab specs accept `kind: "multiplayer"`. All three shells render a segmented switcher (`ui.multiplayer.view_join` and `ui.multiplayer.view_host`) toggling between the room browser and the synthesized hosting form; in Gate 2 UI trees, `"multiplayer"` emits `"browser"` followed by synthesized hosting sections with monotonic `tabOrder`. Setting `sessionFields.showLanAddress: true` in hosting options adds a read-only `hosting_lan_ip` info row backed by `detect_lan_ip()`, normalized to `"<LAN_IP>"` in UI-tree exports for cross-OS determinism.
- **Built-In LAN Discovery, PsyNet PING/LOOKUP3, Port Check, and Pre-Join Probes:**
  - `capabilities.multiplayer.lanDiscovery` (`port`, `prefix`, `format`: `"version_last"` or `"version_first"`, `ttlSeconds`) activates `LanBeaconScanner` across all three cores with strict beacon validation, multi-NIC `/24` deduplication preferring the local subnet, TTL expiry, and a 64-entry cap.
  - `PsyNetClient` implements `PING`/`PONG` (`ping_server` / `pingServer` / `PingServer`, wired to the `"Test Server"` button in the room browser Advanced expander) and two-step challenged `LOOKUP3`/`ROOM`/`NOTFOUND` (`lookup_room` / `lookupRoom` / `LookupRoom`) verifying both game ID and protocol version.
  - When `capabilities.multiplayer.checkHostPort` is `true`, `multiplayer_host` launches verify UDP port availability via `check_udp_port_available` (exclusive bind) before suspending mods or writing session files.
  - When `capabilities.multiplayer.preJoinProbe` is `true`, direct join runs off the UI thread through `probe_host` (when declared in `adapter.hooks`), falling back to PsyNet `LOOKUP3` for relay room codes or `capabilities.multiplayer.hostProbe` (`requestHex`, optional `responsePrefixHex`, `timeoutMs`) via `probe_udp_host` for raw UDP hosts, and prompts for a password when `hasPassword` is reported.


