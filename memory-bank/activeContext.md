# Active Context

## For the human
- Working on: 0.1.8.5 (TASK003). Six commits are written locally; nothing compiled or pushed.
- Works now: testing release 0.1.8.4 (links load, pausing and the loading icon work).
- Blocked / waiting on: the push of `test/room-sync` (it starts the dev build on GitHub).
- Next decision you need to make: push, then after the build and a review of the review fix, the tag `testing_0.1.8.5`.

## Current focus
0.1.8.5 on branch `test/room-sync`: cookies removed, one retry after a bot check, finished videos do not play again, Loop works, one good jump for a friend, icon above the name, and after the code review a friend follows a host skip near the end. `CHANGELOG.md` has the `0.1.8.5` section.

## Open tasks
- TASK003 — in progress — implemented, GitHub build, code review and in-game test pending — [record](tasks/TASK003-version-0.1.8.5.md)
- TASK002 — in progress — released; only the check mark icon is not confirmed — [record](tasks/TASK002-version-0.1.8.4.md)

## Recently finished (last ~5)
- Testing release 0.1.8.4 — published 2026-12-15 (tag `testing_0.1.8.4`, `737f305`; dev build 0 errors, 413 warnings).
- TASK001 — memory bank — completed 2026-12-15.

## Next steps
1. Ask before the push; the GitHub build must show 0 errors and at most 413 warnings.
2. Review of the review fix, then ask before the tag `testing_0.1.8.5`.
3. In-game test (table in the TASK003 record; everyone ticks "Sync debug log" and exports it after).
4. Tick finished items in `Note.txt` (main folder) only after the in-game test.

## Decisions to preserve
- Build only on GitHub; ask before any push and any tag.
- No automatic speed change; on the first check over 1 s off, one jump ahead, buffer paused, start with the room.
- No cookies or accounts, ever.
- Only user actions reach the room.
- The message format is written only in the server's `PROTOCOL.md`.
- No private details in this public memory bank.
