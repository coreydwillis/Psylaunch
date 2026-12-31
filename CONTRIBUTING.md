# Contributing to Psylaunch

Bug reports, design feedback and pull requests are welcome.

## Clean-Room & No-Game-Assets Policy (Required)

1. **No copyrighted game files:** Never commit commercial game executables, archives, textures, audio, scripts, decompiled dumps or screenshots containing copyrighted game assets.
2. **Synthetic fixtures only:** Everything under `demo-game/` and `tests/` must use clean, original MIT-licensed stand-in files and strings.
3. **No secrets or local paths:** Keep tokens, passwords, IP addresses and machine-specific home paths out of commits, tests and logs.

## Cross-Platform Consistency Rules

- Update **Windows** (C# WinForms Fluent), **macOS** (SwiftUI/AppKit) and **Linux** (Python 3 + GTK 4 / `libadwaita`) together whenever changing UI primitives, config drivers, lifecycle flows or schemas.
- Keep all user-facing copy in `strings.json`. Do not hardcode UI labels or tooltips inside platform shell code.
- Any tab, section, control or choice restricted to a subset of OSes must declare a `platformReason` explaining why.

## Issue Claiming & Pull Requests

- Check existing labels and recent comments before starting work. Claim an issue with `claimed: Antigravity` or `claimed: Codex` (or comment if contributing manually) so work does not overlap.
- Batch related small changes and their tests into a single branch per [AGENTS.md](AGENTS.md).
- Run focused offline checks (schema lint and unit tests) before pushing, and note in the PR description anything that could not be verified on a real OS or game copy.
- Update documentation alongside code. Write plainly and don't use em dashes.

## Reporting Bugs

When filing a bug report, include:

- Psylaunch version (or commit SHA) and consuming game if applicable
- Operating system, version and display scaling (for example Windows `150%`, macOS Retina, Linux Wayland or Flatpak)
- Minimal `launcher.json` / `strings.json` reproduction or redacted problem report
