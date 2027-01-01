# Making Breaking Changes in Psylaunch

Consuming games pin immutable Psylaunch releases via `psylaunch.lock.json` and are validated on every schema/core/shell change by Gate 5 (`canaries/canaries.json`).

When an intentional breaking change is required:

1. **Bump the version:** Increment the major or minor version in `VERSION` following Semantic Versioning.
2. **Document the migration:** Add a migration note in the release notes and update `docs/architecture.md` and `docs/consuming.md` with exact before/after schema or adapter examples.
3. **Update Gate 5 canaries:** Open pull requests in consuming repositories (`brain-tumbler`, `DCotE-Launcher`, etc.) to update their manifests/adapters, then update their pinned commit SHAs in `canaries/canaries.json` in a dedicated PR.
4. **Never break a published tag:** Fixes and migrations always ship as a new tagged release.
