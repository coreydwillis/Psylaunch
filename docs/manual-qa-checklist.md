# Manual Release QA Checklist (v0.1.0)

Automated CI covers schema lint, 3-OS UI-tree parity, DPI/clipping snapshots, `psynet_server` contract tests, and packaged `--play` / update / rollback flows. The following items require manual verification on physical or desktop-session hosts before publishing a release:

## Platform Security & Packaging
- [ ] **macOS Gatekeeper:** Open the `.dmg` and launch the `.app` on a clean macOS 14+ host; verify notarization (or document unsigned right-click Open behavior if unsigned).
- [ ] **Windows SmartScreen:** Run the `.exe` on a clean Windows 10/11 host; verify Authenticode signature (or document SmartScreen prompt if unsigned).
- [ ] **Steam Deck Gaming Mode:** Launch via SteamOS Gaming Mode (Gamescope), verify controller navigation, on-screen layout, and exit back to Steam.

## Screen Readers & Accessibility
- [ ] **Windows Narrator:** Navigate Home, Settings, Hosting, and Public Games; verify `AccessibleName` and `AccessibleDescription` announcements.
- [ ] **macOS VoiceOver:** Navigate with `VO+Right`/`VO+Left`; verify labels, player-count badge, and room browser rows.
- [ ] **Linux Orca:** Navigate with `Tab` and arrows in GTK 4 / libadwaita; verify accessible labels and status announcements.
