# Game Adapter Protocol & Config Drivers

Psylaunch connects declarative UI controls in `launcher.json` to game behavior through two layers:

1. **In-Process Config Drivers** (roughly 85% of controls): zero custom code.
2. **JSON-over-stdio Game Adapter** (roughly 15% of controls): one cross-platform hook executable or script owned by the game repository.

Formal schemas live in [schemas/game-adapter.schema.json](../schemas/game-adapter.schema.json) and [schemas/launcher.schema.json](../schemas/launcher.schema.json).

## 1. Config Drivers

### `launcher_json`
- Stores settings in `settingsSchema.storeFile` (defaulting to a user-writable app data folder).
- Includes `"schemaVersion"` matching `settingsSchema.version`.
- Runs declarative `settingsSchema.migrations` (`renameKey`, `setDefault`, `deleteKey`, `mapValues`) atomically (write temp file, fsync, replace) before exposing values to the UI.
- Set `"ephemeral": true` for values that must not persist to disk.

### `ini`
- Reads and writes INI files while preserving comments, blank lines and key ordering.
- Formats values using `format`: `bool_01`, `bool_true_false`, `int`, `float`, `scaled_int` (multiplied by `scale`) or `string`.
- Tracks file modification time (`reloadOnExternalEdit`, default `true`) so changes made inside the game's own menus appear automatically when returning to the launcher.

### `launch_plan`
- Maps control values directly into CLI arguments (`arg`, `argTemplate`) or environment variables (`envVar`) merged into the final launch plan.

### `adapter`
- Delegates storage or side effects to the Game Adapter (`on_setting_changed`).
- `secret` controls are **forbidden** from binding to persistent plaintext `launcher_json` or `ini` drivers; Gate 1 requires `"driver": "adapter"` (with `"storage": "memory"` or `"keychain"`) or `"ephemeral": true`.

## 2. Game Adapter Subprocess Contract

### Invocation & Safety Rules
- Configured in `launcher.json`:
  ```json
  "adapter": {
    "command": ["python3", "adapter.py"],
    "protocolVersion": 1,
    "timeoutMs": 15000
  }
  ```
- Invoked directly as `[*command, "--json", hook]` with **no shell interpolation** (`shell=False` / argv execution).
- Exactly one UTF-8 JSON request object is sent on `stdin` (matching `$defs/request`).
- Non-streaming hooks write exactly one UTF-8 JSON response object to `stdout` (matching `$defs/response`).
- `prepare_install` writes newline-delimited JSON (NDJSON) events to `stdout`: zero or more `progress` events (`fraction` in `0.0..1.0`, `message`, optional `step`) followed by one terminal `done` event. The `done` event's `result` object may include `gameDir` (or `installedGameDir`, validated against manifest `fileMarkers` before auto-selection), `message` (displayed until closed), and `refreshSettings` (`true` to reload stores).
- When `capabilities.installer.supportsCancel` or `supportsHide` is `false`, the preparation dialog disables mid-run cancellation or hides the *Hide* button while still allowing failure log export once finished.
- Diagnostic text goes to `stderr` and is scrubbed for secrets and local paths before appearing in problem reports.
- Process exit code `0` means a valid JSON envelope was written (even if `"ok": false` carries a structured recoverable error); non-zero exit codes indicate an unexpected adapter crash.
- Default timeout is `15000` ms (`prepare_install` uses a longer user-cancelable timeout).

### Standard Hooks

| Hook | Purpose | Result Shape (`$defs/*`) |
| :--- | :--- | :--- |
| `detect_game` | Find installs outside standard store rules | `detectGameResult` (`candidates[]`) |
| `verify_edition` | Classify copy (`supported`, `compatible`, `unsupported`, `unknown`) and list missing files | `verifyEditionResult` |
| `prepare_install` | Run post-unpack patching, mod setup or static recompilation with live progress | NDJSON `prepareInstallEvent` |
| `read_settings` | Optional hook returning `{ "settings": { key: value } }` for `adapter_managed` controls on startup | `readSettingsResult` (`settings{}`) |
| `on_setting_changed` | Handle custom side effects on edit and during *Restore Defaults* | `onSettingChangedResult` |
| `run_action` | Execute button callbacks from `action_row` controls | `runActionResult` |
| `build_launch_plan` | Produce final `{ executable, args, cwd, env, preflightWarnings }` and optional `secretEnv` | `buildLaunchPlanResult` |

Older adapters that do not implement `read_settings` fall back to manifest defaults for `adapter_managed` controls.

### Launch Context (`build_launch_plan`)
When invoking `build_launch_plan`, the launcher passes:
- `payload.launchMode`: declared mode from `home.launchModes` (such as `"default"`, `"multiplayer_join"`, `"multiplayer_host"`, or `"multiplayer_menu"`).
- `payload.hosting`: when `launchMode` is `"multiplayer_host"` (or hosting options exist), includes `{ "mode", "world", "rules" }` with `rules` filtered to rules visible for the active hosting mode.
- `payload.invite`: optional invite metadata object when joining a session.
- `payload.secrets`: a key/value map of `secret` controls sent over `stdin` only. Never place secret values in `args`, `env`, `preflightWarnings`, logs, UI-tree dumps, or Problem Reports.
- Optional `secretEnv` in the adapter response injects secret values (such as a host password) solely into the spawned game process environment. `secretEnv` values are never written to `--launch-plan-out` dumps (only key names are omitted/redacted), logs, or Problem Reports.
- For multiplayer launches, `psynet-session.json` is written before `build_launch_plan` runs, and the spawned game receives `PSYLAUNCH_DATA_DIR`, `PSYNET_SESSION_PATH`, and `PSYNET_STATUS_PATH` unless overridden in `env`.

### Secret Redaction
- Never echo values of `secret` controls (such as room passwords or API tokens) back in `stdout` messages, `stderr` logs, `preflightWarnings` or Problem Reports.
- Redact sensitive keys (`password`, `token`, `secret`, `api_key`, `authorization`, `room_code`, `invite`) and user home directories before storing diagnostic logs.
