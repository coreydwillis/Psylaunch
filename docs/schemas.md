# Manifest Schemas & Compatibility

Psylaunch uses Draft 2020-12 JSON Schemas under `schemas/` to validate every manifest and contract file before builds or releases run.

| Schema File | Consumer / Runtime File | Purpose |
| :--- | :--- | :--- |
| [schemas/launcher.schema.json](../schemas/launcher.schema.json) | `launcher.json` | Product identity, capabilities, settings schema version/migrations, adapter command, Home layout, navigation tabs, controls and bindings |
| [schemas/strings.schema.json](../schemas/strings.schema.json) | `strings.json` | All user-facing copy, optional search keywords and translator notes |
| [schemas/hosting-options.schema.json](../schemas/hosting-options.schema.json) | `hosting-options.json` | Optional `in_game_lobby` Hosting modes, worlds and mode-filtered rules |
| [schemas/psylaunch-lock.schema.json](../schemas/psylaunch-lock.schema.json) | `psylaunch.lock.json` | Pinned Psylaunch release version, commit SHA and tarball SHA-256 |
| [schemas/game-adapter.schema.json](../schemas/game-adapter.schema.json) | Game Adapter stdio | Protocol v1 request, response and NDJSON progress event envelopes |

## Versioning & Compatibility Rules

- Every manifest and protocol file includes `"schemaVersion": 1` (or `"protocolVersion": 1` for the Game Adapter).
- Additive, backward-compatible optional fields keep version `1`.
- Renaming, removing or changing the meaning of required fields bumps the version number and ships with a migration guide in release notes.
- Consumers pin exact releases in `psylaunch.lock.json` and review upgrades through automated draft PRs.

## Running Gate 1 Offline

```sh
python3 tools/lint_manifest.py demo-game --check-platform-docs demo-game/PLATFORMS.md
```

When `jsonschema` is installed, the linter runs full Draft 2020-12 schema validation in addition to semantic checks (string key resolution, zero inline copy, `std.*` inheritance/override rules, bounds checking, `secret` binding safety, migration graph integrity and mandatory `platformReason` annotations).
