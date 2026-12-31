# Security Policy

## Supported Versions

Security fixes go into the latest tagged release on the [releases page](https://github.com/coreydwillis/Psylaunch/releases). Older releases are not backported.

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for security vulnerabilities.

Instead, report them privately through **GitHub Security Advisories** (`Security` -> `Advisories` -> `Report a vulnerability` on `coreydwillis/Psylaunch`).

Include:

- Affected Psylaunch version or commit and OS (Windows / macOS / Linux)
- Minimal reproduction steps, manifest or packet sample
- Any relevant redacted diagnostic output

## Security Scope

Issues in scope include:

- Bypassing HTTPS host allowlists or SHA-256 verification in the self-updater or `psylaunch.lock.json` fetcher
- Path traversal or unsafe overwrites during installer/archive extraction or update rollback
- Command injection or improper argument handling when invoking Game Adapters
- Leaking credentials, room passwords or private local paths in logs, exported hosting files or problem reports
- Crashes, spoofing or parsing bugs in `PSYRELAY1` UDP directory handling
