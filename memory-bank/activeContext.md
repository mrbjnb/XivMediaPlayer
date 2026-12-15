# Active Context

## For the human
- Working on: 0.1.8.4 (TASK002). All four commits are written locally; nothing compiled or pushed.
- Works now: 0.1.8.3 is published; the memory bank (TASK001) is complete and goes out with the next push.
- Blocked / waiting on: your OK to push `test/room-sync` (a push starts the dev build on GitHub).
- Next decision you need to make: push, then after the build and a code review, the tag `testing_0.1.8.4`.

## Current focus
0.1.8.4 on branch `test/room-sync`: the friend's videos do not load, and the host's video does not stay paused while the room waits. Four local commits: sync debug log, link wait, repeated pause, seek-bar and skip fixes. `CHANGELOG.md` has the `0.1.8.4` section.

## Open tasks
- TASK002 — in progress — implemented, GitHub build, code review and in-game test pending — [record](tasks/TASK002-version-0.1.8.4.md)

## Recently finished (last ~5)
- TASK001 — memory bank — completed 2026-12-15; published with the 0.1.8.4 push.
- Testing release 0.1.8.3 — published 2026-12-15 (tag `testing_0.1.8.3`, `d84d3c0`; dev build 0 errors, 413 warnings). No task record; see `progress.md`.

## Next steps
1. Ask before the push; the GitHub build must show 0 errors and at most 413 warnings.
2. Code review, then ask before the tag `testing_0.1.8.4`.
3. In-game test with a friend (table in the TASK002 record; both tick "Sync debug log").
4. Tick finished items in `Note.txt` (main folder) only after the in-game test.

## Decisions to preserve
- Build only on GitHub; ask before any push and any tag.
- No automatic speed change; jump on the first check over 1 s off.
- Only user actions reach the room.
- The message format is written only in the server's `PROTOCOL.md`.
- No private details in this public memory bank.
