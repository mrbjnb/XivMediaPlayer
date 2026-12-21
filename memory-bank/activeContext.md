# Active Context

## For the human
- Working on: 0.1.8.8 (TASK006) on top of 0.1.8.7 (TASK005, tested in the game). Six part commits, a review fix commit and memory bank commits are written locally; code review approved; nothing compiled, pushed or tested.
- Works now: testing release 0.1.8.4 (links load, pausing and the loading icon work).
- Blocked / waiting on: the push of `test/room-sync` (it starts the dev build on GitHub).
- Next decision you need to make: push, then after the build and a code review, the tag `testing_0.1.8.8`.

## Current focus
0.1.8.8 on the same branch: `/xmpupdate` removed, the One line subtitle box can follow the TV, BiniLyrics and uploaded YouTube captions as lyric sources for YouTube Music links, a video that ended is not started again, Refresh restarts the player (also on a locked TV) and Clear replaces Kill, and `/media uisnap` measures the edge around things in front of the TV. `CHANGELOG.md` has the `0.1.8.8` section.

0.1.8.7 on the same branch: the end safety net waits 3 s (not what is left plus 3 s), a friend's jump plays on and measures where it landed before it waits, and names in front of the TV lose the faint dark glow. `CHANGELOG.md` has the `0.1.8.7` section.

0.1.8.6 on the same branch: a safety net that notices a finished video when VLC never reports its end (Loop, queue and the room's stop then work), friends jump back when the host skips back, and a fuller sync log (every seek with its reason, the host's first 5 s after a start). `CHANGELOG.md` has the `0.1.8.6` section.

0.1.8.5 on branch `test/room-sync`: cookies removed, one retry after a bot check, finished videos do not play again, Loop works, one good jump for a friend, icon above the name, and after the code review a friend follows a host skip near the end. `CHANGELOG.md` has the `0.1.8.5` section.

## Open tasks
- TASK006 — in progress — implemented, code review approved, fix round added; GitHub build and in-game test pending — [record](tasks/TASK006-version-0.1.8.8.md)
- TASK004 — in progress — tested once in the game; follow-ups in TASK005 — [record](tasks/TASK004-version-0.1.8.6.md)
- TASK003 — in progress — released as testing_0.1.8.5, tested once in the game; follow-ups in TASK004 — [record](tasks/TASK003-version-0.1.8.5.md)
- TASK002 — in progress — released; only the check mark icon is not confirmed — [record](tasks/TASK002-version-0.1.8.4.md)

## Recently finished (last ~5)
- TASK005 (0.1.8.7) — tested in the game 2026-12-21: start together, drift, pause and the end all fine; jump landing not tested.
- Testing release 0.1.8.5 — published 2026-12-16 (tag `testing_0.1.8.5` at `1ea8e4f`; dev build 0 errors, 413 warnings).
- Testing release 0.1.8.4 — published 2026-12-15 (tag `testing_0.1.8.4`, `737f305`; dev build 0 errors, 413 warnings).
- TASK001 — memory bank — completed 2026-12-15.

## Next steps
1. Ask before the push; the GitHub build must show 0 errors and at most 413 warnings.
2. Code review, then ask before the tag `testing_0.1.8.8`.
3. In-game test (table in the TASK006 record; everyone ticks "Sync debug log" and exports it after).
4. Tick finished items in `Note.txt` (main folder) only after the in-game test.

## Decisions to preserve
- Build only on GitHub; ask before any push and any tag.
- The end of a video is noticed by the safety net too (VLC's end event can be missing); only one of them ends a video.
- A friend jumps back after a real host skip back when more than 3 s ahead.
- No automatic speed change; on the first check over 1 s off, one jump ahead that plays on, measure where VLC landed, then wait paused for the room (or jump again, further by the shortfall).
- No cookies or accounts, ever.
- Only user actions reach the room.
- The message format is written only in the server's `PROTOCOL.md`.
- No private details in this public memory bank.
