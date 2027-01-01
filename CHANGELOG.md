# Changelog

All notable changes to Psylaunch are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Draft 2020-12 JSON Schemas (`launcher`, `strings`, `hosting-options`, `psylaunch-lock`, `game-adapter`, `theme-tokens`, `psynet-session`, `psynet-status`).
- `std.*` Standard Control Library (`core/std_controls.json`), cross-platform string localization keys, and `tools/check_shell_strings.py`.
- Three native OS shells: Windows C# 7.3 Fluent 2 WinForms, macOS SwiftUI/AppKit, and Linux GTK 4 + `libadwaita`.
- 4-gate cross-OS Parity CI (Gate 1 schema/manifest/token lint, Gate 2 UI-tree structural parity, Gate 3 core golden contracts, Gate 4 DPI and Light/Dark visual snapshots).
- Multi-store Game Finder and GOG offline backup installer extraction (`#10`).
- Streaming First-Run Preparation modal and redacted Problem Reports (`#11`).
- Transactional GitHub Releases Self-Updater with startup-crash rollback (`#12`).
- `examples/starlight-odyssey/` showcase with 3-OS Light/Dark screenshots (`#19`).
- Shared theme tokens (`core/theme_tokens.json`), `product.theme` per-game overrides, and `PsyNetFiles` session/status handoff helpers (`#31`).
- GitHub issue templates, PR template, Dependabot, and CodeQL workflows (`#33`).
