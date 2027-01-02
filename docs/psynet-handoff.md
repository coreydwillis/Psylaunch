# PsyNet Theme Tokens and Session File Handoff

This document defines the shared theme token contract and session/status file handoff between `Psylaunch` and `psynet-ui` (and `psynet-server` / game adapters).

## 1. Shared Theme Tokens

- Canonical token file: `core/theme_tokens.json`
- JSON Schema: `schemas/theme-tokens.schema.json` (`schemaVersion: 1`)
- Gate 1 validator: `tools/check_theme_tokens.py` (verifies schema validity and WCAG AA text contrast >= 4.5:1 for `light` and `dark`, >= 7.0:1 for `highContrast`, and >= 3.0:1 for `focusRing` UI contrast).

### Token Groups

- `colors.light`, `colors.dark`, `colors.highContrast`:
  - Surfaces: `window`, `surface`, `surfaceAlt`, `card`, `border`, `divider`
  - Text: `textPrimary`, `textSecondary`, `onAccent`
  - Accent and focus: `accent`, `accentHover`, `accentPressed`, `focusRing`
  - Status: `good`, `warn`, `bad`
  - Hero and pill: `heroStart`, `heroEnd`, `heroText`, `heroSubtext`, `pillBackground`, `pillForeground`
- `spacing`: `xs` (4), `sm` (8), `md` (12), `lg` (16), `xl` (24)
- `radius`: `sm` (4), `md` (8), `lg` (12), `pill` (999)
- `typography`: `caption` (11), `body` (13), `bodyStrong` (13), `subtitle` (15), `title` (18), `heroTitle` (22)
- `focusRing`: `width` (2), `offset` (2)

### Per-Game `product.theme` Overrides

A game `launcher.json` may specify optional `#RRGGBB` overrides under `product.theme`:

- `accent`
- `heroStart`
- `heroEnd`
- `pillBackground`
- `pillForeground`

`tools/lint_manifest.py` validates `product.theme` against WCAG AA contrast (>= 4.5:1) using `validate_product_theme` in `tools/check_theme_tokens.py`.

## 2. Session and Status Files

All PsyNet IPC files live in the launcher's `dataDir` (never inside the game install directory) and are capped at `65536` bytes. Psylaunch exports `PSYLAUNCH_DATA_DIR`, `PSYNET_SESSION_PATH`, and `PSYNET_STATUS_PATH` to the spawned game process and packages `core/theme_tokens.json` with every release bundle.

| File | Schema | Owner (Writer) | Reader | TTL | Permissions |
| --- | --- | --- | --- | --- | --- |
| `psynet-session.json` | `schemas/psynet-session.schema.json` | Psylaunch (written before `build_launch_plan`) | `psynet-ui` / game adapter | 300s (`ttlSeconds` / `createdAtUtc` / `createdAtUnix`) | `0600` (POSIX) |
| `psynet-status.json` | `schemas/psynet-status.schema.json` | `psynet-ui` / game adapter | Psylaunch (polled live while game runs) | 60s (`updatedAtUtc` / `updatedAtUnix`) | `0600` (POSIX) |

### Security and Lifecycle Rules

1. **No passwords or secrets:** Neither `psynet-session.json` nor `psynet-status.json` may contain password, passcode, secret, or token keys (`hasPassword` boolean is allowed). `PsyNetFiles` in Python, Swift, and C# rejects any payload containing sensitive keys on both write and read, and `schemas/psynet-session.schema.json` enforces `propertyNames` on `hosting.rules`. Host passwords may be passed only via `secretEnv` in `build_launch_plan`, which is injected solely into the spawned child process and never written to disk, logs, or `--launch-plan-out`.
2. **Roles and additive fields:** `psynet-session.json` supports `role` values `"host"`, `"join"`, and `"menu"` (`server` and `room` are required for `"host"` and `"join"`). It includes `createdAtUtc`, `createdAtUnix`, `ttlSeconds`, and (for `"host"`) `hosting` with `mode`, `world`, `rules`, `visibility`, `port`, and `saveSlot`.
3. **Transition compatibility:** `psynet-status.json` accepts `state` values `idle`, `connecting`, `in_room`, `hosting`, `connected`, `error`, `failed`, and `disconnected`, plus optional `gameId` and `updatedAtUnix` (`maxPlayers` minimum `0`). During transition, `PsyNetFiles` also accepts and normalizes `psynet-ui` provisional snake_case aliases (`game_id`, `room_code`, `max_players`, `error_code`, `updated_at_unix`).
4. **Atomic writes:** Writers write to a temporary file in `dataDir`, set `0600` permissions on POSIX, and atomically replace the target file.
5. **Symlink and size protection:** Readers reject symlinks (`ReparsePoint` on Windows) and files larger than `65536` bytes.
6. **Staleness and cleanup:** Readers ignore files whose UTC or Unix timestamp exceeds the TTL, and `delete_psynet_session` / `DeleteSession` / `deleteSession` removes `psynet-session.json` on launch failure, cancellation, or game exit.
7. **Unknown `schemaVersion`:** Readers reject any `schemaVersion` other than `1`.

## 3. Legacy Game Adapter Translation

Existing games with text-based multiplayer handoff files do not need to change their in-game formats immediately; their Psylaunch game adapter translates between `psynet-session.json` / `psynet-status.json` and the game's native files:

- **DCotE:** Adapter reads `psynet-session.json` (or `launchContext.invite`) and writes `multiplayer-session.txt`, and translates `multiplayer-status.txt` into `psynet-status.json` (`schemaVersion: 1`).
- **Brain Tumbler:** Adapter translates `join-request.txt` / IPC join requests and `psynet-session.json` into the mod's launch arguments and updates `psynet-status.json` while the game is running.
