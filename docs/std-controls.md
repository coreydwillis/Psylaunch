# Standard Control Library (`std.*`)

Psylaunch ships a machine-readable library of reusable launcher controls in [core/std_controls.json](../core/std_controls.json). Using `std.*` presets keeps naming, units, defaults, search keywords and hardware detection consistent across Windows, macOS and Linux.

## Consumer Usage Rules

For every `std.*` control, a game manifest (`launcher.json`) can choose one of three patterns:

1. **Use as-is:** reference `"use": "std.<family>.<name>"` and supply `"bind"` (or `"bindByPlatform"` for per-OS config layouts) when `requiresBind` is `true` (built-in launcher controls such as `std.launcher.appearance` or `std.game.saves_folder` require no bind).
2. **Customize:** override any field listed in `overridableFields`: `titleKey`, `subtitleKey`, `unitKey`, `placeholderKey`, `buttonLabelKey`, `keywords`, `default`, `min`, `max`, `step`, `choices`, `actions`, `presets`, `bindByPlatform`, `bindingControlId`, `rebindControlId`, `callouts`, `supportedTypes`, `slotControls`, `extraHints`, `platforms`, `environments`, `platformReason`, `visibleWhen` or `enabledWhen`.
   - Changing a preset's semantic `type` is rejected by Gate 1. Define a custom control ID without `use` if you need a different widget primitive.
   - Any `platforms` restriction excluding at least one OS requires `platformReason`.
   - Use `bindByPlatform` when a game reads the same setting from different files, sections, keys or inversion rules on Windows, macOS and Linux. Secret controls cannot bind to persistent files or `launch_plan` on any OS inside `bindByPlatform`.
3. **Omit or replace:** simply leave the `std.*` control out of `tabs`, or declare a custom control with your own `id`, `type`, `titleKey` and `bind`.

## Catalog Overview

| Family | Control ID | Type | Default | Hardware / OS Behavior |
| :--- | :--- | :--- | :--- | :--- |
| Display | `std.display.resolution` | `choice` | `"auto"` | Enumerates primary monitor physical modes (`EnumDisplaySettings` / `CGDisplayCopyAllDisplayModes` / GDK monitors), Steam Deck `1280x800`, and gamescope dimensions in interactive mode; preserves unavailable saved values; skips marking `"custom"` unavailable when a game defines a custom choice; uses fixed catalog list in `--demo`, `--dump-ui-tree`, and `--snapshot` |
| Display | `std.display.window_mode` | `segmented` | `"fullscreen"` | `borderless` restricted to `windows` (native fullscreen on macOS/Linux is already borderless) |
| Display | `std.display.vsync` | `toggle` | `true` | Standard boolean toggle |
| Display | `std.display.frame_rate_cap` | `slider` | `60` | Range `30` to `240` FPS |
| Display | `std.display.fov` | `slider` | `100` | Range `70` to `140` % |
| Display | `std.display.gamma` | `slider` | `1.0` | Range `0.5` to `2.0`, step `0.05` |
| Display | `std.display.show_fps` | `toggle` | `false` | Toggles in-game framerate overlay |
| Graphics | `std.graphics.anti_aliasing` | `choice` | `0` | Off / 2x MSAA / 4x MSAA (games can add MetalFX or custom entries with `platformReason`) |
| Graphics | `std.graphics.anisotropic_filtering` | `choice` | `16` | Off / 4x / 8x / 16x |
| Audio | `std.audio.master_volume` | `slider` | `100` | Range `0` to `100` % |
| Audio | `std.audio.music_volume` | `slider` | `100` | Range `0` to `100` % |
| Audio | `std.audio.sfx_volume` | `slider` | `100` | Range `0` to `100` % |
| Audio | `std.audio.speaker_mode` | `segmented` | `"stereo"` | Stereo / Headphones & Spatial / 5.1 Surround |
| Accessibility | `std.accessibility.subtitles` | `toggle` | `true` | Enables dialogue subtitles |
| Accessibility | `std.accessibility.subtitle_size` | `slider` | `100` | Range `50` to `200` %, step `5` |
| Accessibility | `std.accessibility.subtitle_color` | `color` | `"#FFFFFF"` | Hex RGB color swatch picker |
| Accessibility | `std.accessibility.subtitle_background` | `slider` | `80` | Range `0` to `100` %, step `5` (subtitle backdrop opacity) |
| Accessibility | `std.accessibility.camera_shake` | `slider` | `100` | Range `0` to `100` %, step `5` |
| Accessibility | `std.accessibility.flashes` | `slider` | `100` | Range `0` to `100` %, step `5` |
| Controls | `std.controls.mouse_sensitivity` | `slider` | `100` | Range `10` to `500` %, step `5` |
| Controls | `std.controls.invert_y` | `toggle` | `false` | Inverts vertical look axis |
| Controls | `std.controls.controller_enabled` | `toggle` | `true` | Enables gamepad input |
| Controls | `std.controls.prompt_icons` | `choice` | `"auto"` | Dynamic prompt packs or auto-populated from `capabilities.controller.supportedTypes` plus Automatic |
| Controls | `std.controls.rebind_table` | `rebind_table` | N/A | Conflict-swapping keyboard, mouse and gamepad bindings |
| Controls | `std.controls.controller_diagram` | `controller_diagram` | N/A | Interactive Xbox / PlayStation / Nintendo vector diagram with optional `rebindControlId`, `slotControls`, and `extraHints` live syncing |
| Controls | `std.controls.controller_status` | `info_row` | N/A | Live detected controller status (including unsupported-type warning suffix when unbound) |
| Controls | `std.controls.controller_rumble` | `toggle` | `true` | Enables controller vibration feedback |
| Controls | `std.controls.stick_deadzone` | `slider` | `24` | Range `5` to `60` %, step `1` |
| Controls | `std.controls.stick_sensitivity` | `slider` | `100` | Range `10` to `300` %, step `5` |
| Controls | `std.controls.stick_curve` | `slider` | `200` | Range `100` to `300` %, step `10` |
| Controls | `std.controls.controller_rumble_strength` | `slider` | `100` | Range `0` to `200` %, step `5` |
| Controls | `std.controls.controller_gyro_mode` | `choice` | `"off"` | Off / Lean / Aim / Aim while holding trigger |
| Controls | `std.controls.controller_gyro_sensitivity` | `slider` | `100` | Range `25` to `400` %, step `5` |
| Controls | `std.controls.controller_gyro_invert` | `toggle` | `false` | Inverts gyro motion axes |
| Controls | `std.controls.controller_touchpad_mode` | `choice` | `"cursor"` | Mouse Cursor / Buttons / Off |
| Controls | `std.controls.controller_touchpad_left` | `choice` | `"select"` | Action mapped to left touchpad click (15 standard gamepad buttons including `none`) |
| Controls | `std.controls.controller_touchpad_right` | `choice` | `"start"` | Action mapped to right touchpad click (15 standard gamepad buttons including `none`) |
| Launcher | `std.launcher.appearance` | `segmented` | `"system"` | Built-in System / Light / Dark switcher |
| Launcher | `std.launcher.update_channel` | `segmented` | `"stable"` | Built-in Stable / Pre-release channel selector |
| Launcher | `std.launcher.check_updates_on_start` | `toggle` | `true` | Built-in quiet startup update check (24-hour throttle) |
| Launcher | `std.launcher.problem_report` | `action_row` | N/A | Built-in redacted diagnostic report action |
| Game | `std.game.install_location` | `path_picker` | N/A | Built-in game directory selector (portal-safe on Flatpak) |
| Game | `std.game.saves_folder` | `action_row` | N/A | Built-in open saves directory action |
