# Active Context

## For the human
- Working on: the memory bank (TASK001), rebuilt in the standard layout; 0.1.8.4 (TASK002) is planned.
- Works now: 0.1.8.3 is published; the host sees no lag when pasting and the picture looks normal.
- Blocked / waiting on: your OK to push (memory bank reviewed 2026-12-15, findings fixed).
- Next decision you need to make: push the plugin documents commit now, or with the 0.1.8.4 push (a push starts a dev build).

## Current focus
Finish the memory bank (waiting for the push) (documents only, branch `test/room-sync`; reviewed 2026-12-15, findings fixed). After that, 0.1.8.4 in a separate session: the friend's videos do not load, and the host's video does not stay paused while the room waits.

## Open tasks
- TASK001 — in progress — reviewed, waiting for your OK to push — [record](tasks/TASK001-create-memory-bank.md)
- TASK002 — pending — 0.1.8.4 planned, NOT built — [record](tasks/TASK002-version-0.1.8.4.md)

## Recently finished (last ~5)
- Testing release 0.1.8.3 — published 2026-12-15 (tag `testing_0.1.8.3`, `d84d3c0`; dev build 0 errors, 413 warnings). No task record; see `progress.md`.

## Next steps
1. Memory bank reviewed; ask before any push.
2. Plan approval for TASK002, then build 0.1.8.4 (4 commits), GitHub build, in-game test.
3. Tick finished items in `Note.txt` (main folder) only after the in-game test.

## Decisions to preserve
- Build only on GitHub; ask before any push and any tag.
- No automatic speed change; jump on the first check over 1 s off.
- Only user actions reach the room.
- The message format is written only in the server's `PROTOCOL.md`.
- No private details in this public memory bank.
