# Project guidance

## Efficient pull requests

- Batch small fixes, default changes and their tests into one work branch. Keep the pull request in draft until several useful items are ready for review.
- Change Windows, macOS and Linux together when modifying UI primitives, schemas, config drivers or lifecycle behavior.
- Run focused offline checks (schema lint and unit tests) while developing. Start full 3-OS platform builds and snapshot checks once the combined commit is ready.
- Separate urgent fixes or breaking schema changes requiring independent review. Record the reason when splitting work.
- Track issue claims (`claimed: Antigravity` or `claimed: Codex`) before starting work and link each item to its pull request.
- Keep copyrighted game files, user paths and secrets out of Git.
- Update documentation alongside code. Write plainly and don't use em dashes.
