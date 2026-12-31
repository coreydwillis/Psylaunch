# Working in This Repository

Read [docs/architecture.md](docs/architecture.md) and [AGENTS.md](AGENTS.md) first.

Psylaunch is a reusable cross-platform game launcher framework for Windows, macOS and Linux, paired with [psynet-server](https://github.com/coreydwillis/psynet-server) for optional multiplayer discovery and room setup.

- Games declare branding, capabilities, tabs and settings in `launcher.json` and `strings.json`, plus one cross-platform Game Adapter.
- Zero game-specific pages, settings defaults or user-facing strings belong in the Windows (C# WinForms), macOS (SwiftUI/AppKit) or Linux (Python 3 + GTK 4 + libadwaita) shells.
- Never commit copyrighted game files, binaries or assets. All test and demo fixtures (`demo-game/`) must use clean, synthetic stand-in files.
- Change Windows, macOS and Linux together so cross-OS UI-tree and snapshot checks stay aligned.
- Claim issues before editing code (`claimed: Antigravity` or `claimed: Codex`).
- Update docs with the code. Write plainly and don't use em dashes.
