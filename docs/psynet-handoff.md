# PsyNet Theme Tokens and Session File Handoff

This document defines the shared theme token contract and session/status file handoff between `Psylaunch` and `psynet-ui` (and `psynet-server` / game adapters).

## 1. Shared Theme Tokens

- Canonical token file: `core/theme_tokens.json`
- JSON Schema: `schemas/theme-tokens.schema.json` (`schemaVersion: 1`)
- Gate 1 validator: `tools/check_theme_tokens.py` (verifies schema validity and WCAG AA text contrast >= 4.5:1 for `light` and `dark`, >= 7.0:1 for `highContrast`, and >= 3.0:1 for `focusRing` UI contrast).

### Token Groups

- `colors.light`, `colors.dark`, `colors.highContrast`:
  - Surfaces: `window`, `surface`, `surfaceAlt`, `card`, `cardStroke`, `divider`
  - Text: `textPrimary`, `textSecondary`, `textTertiary`, `onAccent`
  - Accent and focus: `accent`, `accentHover`, `accentPressed`, `focusRing`
  - Status: `good`, `warn`, `bad`
  - Hero and pill: `heroStart`, `heroEnd`, `heroText`, `heroSubtext`, `pillBackground`, `pillForeground`
- `spacing`: `xs` (4), `sm` (8), `md` (12), `lg` (16), `xl` (24)
- `radius`: `sm` (6), `md` (10), `lg` (12), `pill` (999)
- `typography`: `titleSize` (20), `subtitleSize` (15), `bodySize` (14), `captionSize` (12), `monoFontFamily` (`monospace`)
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

All PsyNet IPC files live in the launcher's `dataDir` (never inside the game install directory) and are capped at `65536` bytes.

| File | Schema | Owner (Writer) | Reader | TTL | Permissions |
| --- | --- | --- | --- | --- | --- |
| `psynet-session.json` | `schemas/psynet-session.schema.json` | Psylaunch (before game launch) | `psynet-ui` / game adapter | 300s (`createdAtUtc`) | `0600` (POSIX) |
| `psynet-status.json` | `schemas/psynet-status.schema.json` | `psynet-ui` / game adapter | Psylaunch | 60s (`updatedAtUtc`) | `0600` (POSIX) |

### Security and Lifecycle Rules

1. **No passwords or secrets:** Neither `psynet-session.json` nor `psynet-status.json` may contain password, passcode, secret, or token keys (`hasPassword` boolean is allowed). `PsyNetFiles` in Python, Swift, and C# rejects any payload containing sensitive keys on both write and read.
2. **Atomic writes:** Writers write to a temporary file in `dataDir`, set `0600` permissions on POSIX, and atomically replace the target file.
3. **Symlink and size protection:** Readers reject symlinks (`ReparsePoint` on Windows) and files larger than `65536` bytes.
4. **Staleness and cleanup:** Readers ignore files whose UTC timestamp exceeds the TTL (`300s` for `psynet-session.json`, `60s` for `psynet-status.json`), and Psylaunch deletes `psynet-session.json` when the game exits or when `delete_psynet_session` is called.
5. **Unknown `schemaVersion`:** Readers reject any `schemaVersion` other than `1`.

## 3. Legacy Game Adapter Translation

Existing games with text-based multiplayer handoff files do not need to change their in-game formats immediately; their Psylaunch game adapter translates between `psynet-session.json` / `psynet-status.json` and the game's native files:

- **DCotE:** Adapter reads `psynet-session.json` (or `launchContext.invite`) and writes `multiplayer-session.txt`, and translates `multiplayer-status.txt` into `psynet-status.json` (`schemaVersion: 1`).
- **Brain Tumbler:** Adapter translates `join-request.txt` / IPC join requests and `psynet-session.json` into the mod's launch arguments and updates `psynet-status.json` while the game is running.
