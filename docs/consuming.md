# Consuming Psylaunch

This guide covers onboarding a game repository to Psylaunch, pinning immutable releases, local development, packaging, and automated updates.

## 1. Pinning a Release (`psylaunch.lock.json`)

Commit a `psylaunch.lock.json` file at the root of your game repository:

```json
{
  "schemaVersion": 1,
  "repo": "coreydwillis/Psylaunch",
  "version": "0.1.0",
  "commit": "<40-char-git-sha>",
  "sha256": "<64-char-tarball-sha256>"
}
```

Fetch and verify the pinned release into `.psylaunch/` using only the Python standard library:

```bash
python3 tools/psylaunch_fetch.py fetch --lock psylaunch.lock.json --dest .psylaunch --release
```

- `--release` refuses `PSYLAUNCH_PATH` local overrides and enforces SHA-256 and commit verification before extraction.
- `--offline` / `--tarball <path>` supports air-gapped or Flathub builds using a vendored tarball.

## 2. Local Development (`PSYLAUNCH_PATH`)

To test unreleased Psylaunch changes against your game manifest:

```bash
PSYLAUNCH_PATH=../Psylaunch python3 tools/psylaunch_fetch.py fetch
```

`psylaunch_fetch.py` prints a warning whenever `PSYLAUNCH_PATH` is active and refuses it when `--release` is passed.

## 3. Upgrading and Rolling Back

To upgrade to a new tagged Psylaunch release:

```bash
python3 tools/psylaunch_fetch.py update --version 0.2.0 --lock psylaunch.lock.json
# Or track the latest release on a channel:
python3 tools/psylaunch_fetch.py update --latest --channel stable --lock psylaunch.lock.json
```

To roll back, revert `psylaunch.lock.json` to the previous commit and re-run `psylaunch_fetch.py fetch`.

For automated updates, copy `packaging/workflows/update-psylaunch.yml` into your consumer repository's `.github/workflows/` and set `manifest_dir` (and optional `lock_path`, `channel`, or `check_command`). It calls `coreydwillis/Psylaunch/.github/workflows/reusable-sync-consumer.yml` on a daily schedule, manual dispatch, or `psylaunch-release` repository dispatch, updates `psylaunch.lock.json`, verifies Gate 1 manifest linting (and your optional check command), and maintains a single PR with release notes.

## 4. Minimum Supported Versions

- **Windows:** Windows 10 (1809+) with .NET Framework 4.7.2 or newer (or .NET 8).
- **macOS:** macOS 14 (Sonoma) or newer, Apple Silicon (`arm64`) and Intel (`x64`).
- **Linux:** Python 3.10+, GTK 4.10+, libadwaita 1.4+, and PyGObject (`gi`).

## 5. Data Directories

Settings, state, logs, and update staging are stored per `product.id`:

- **Windows:** `%LOCALAPPDATA%\Psylaunch\<product.id>`
- **macOS:** `~/Library/Application Support/Psylaunch/<product.id>`
- **Linux:** `$XDG_DATA_HOME/psylaunch/<product.id>` (defaults to `~/.local/share/psylaunch/<product.id>`)

Do not change `product.id` after shipping, as doing so moves the user's settings directory.

## 6. Shipping Your Game Adapter

Players on Windows and macOS often do not have Python installed. Never rely on a system `PATH` Python interpreter in release packages:

- **Option A (Recommended):** Ship your adapter as a native compiled executable (C, Rust, Go, Swift, or C#). This keeps bundle size small (~1-10 MB) and simplifies macOS notarization and Windows Authenticode signing.
- **Option B:** Bundle a standalone Python runtime (for example, `python-build-standalone` or PyInstaller) inside your package. Expect +25-50 MB per OS and ensure every bundled `.dylib`/`.so`/`.pyd` is signed for macOS hardened runtime notarization.

## 7. Asset Naming Format

All packaging templates and the self-updater use one consistent asset naming convention:

```text
<product.id>-<version>-<os>-<arch>.<ext>
```

Examples:
- `starlight-1.0.0-windows-x64.exe`
- `starlight-1.0.0-macos-arm64.dmg`
- `starlight-1.0.0-macos-x64.dmg`
- `starlight-1.0.0-linux-x86_64.tar.xz`

## 8. Signing and Notarization

The templates under `packaging/` work unsigned out of the box for local testing. For public distribution:
- **Windows:** Sign the output `.exe` with `signtool.exe` using your Authenticode certificate.
- **macOS:** Set `CODESIGN_IDENTITY` and `APPLE_NOTARY_PROFILE` before running `packaging/macos/package_macos.sh` to sign with hardened runtime and notarize the `.dmg`.

## 9. Controller Support

Consumers configure supported controller families (`xbox`, `playstation`, `nintendo`), recomp input backends, Nintendo confirm style, and live `rebind_table` diagram syncing declaratively in `launcher.json`. See [docs/controller-support.md](controller-support.md) for the copy-pasteable template and backend matrix.
