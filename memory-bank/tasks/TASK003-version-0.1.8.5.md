# TASK003 - Version 0.1.8.5: cookies removed, bot check, finished videos, Loop, one good jump, icon

**Status:** In Progress  
**Added:** 2026-12-16  
**Updated:** 2026-12-18

## For the human
- Goal: no account at risk; finished videos do not play again; one good jump for a friend who is behind.
- Works: six commits pushed; the dev build had 0 errors and 413 warnings; tested once in the game (see the log below).
- Open: the follow-up fixes are in TASK004 (0.1.8.6).
- Next decision: none here. The tag `testing_0.1.8.5` exists (published 2026-12-16).

## Original Request (summarised)
Three players tested 0.1.8.4. Waiting for links, pausing and the loading icon work. Finished videos played again, a friend who was behind kept jumping, one player got YouTube's bot check, and a code check showed that login cookies could be sent to other websites (seen in code, not checked on the network). The user decided each item on 2026-12-16.

## Thought Process (decisions and certainty)
1. **Cookies: removed completely** (nobody's account may be put at risk). Also `--ignore-config` for yt-dlp, so the player's own config file cannot add a login; its other settings (such as a proxy) no longer apply. Private, age-restricted and members-only videos no longer play.
2. **Bot check:** wait 10 s, try once more, then the room goes on. That the block passes within seconds is likely, not proven.
3. **Replay of finished videos:** VLC's last time is 5-9 s before the real end, so the early-end reload ran. The last 15 s now count as finished. The Loop button had done nothing since June 2026; it works again.
4. **Jump back near the end:** no own fix; it only happened after a wrong reload.
5. **Repeated small jumps:** the video buffered 1.5-5.5 s after each jump. No speed change (user's decision); instead pause, jump ahead, buffer, start when the room gets there.
6. **Icon:** just above the name.
7. **Code review fix:** near the end a friend did not follow a host skip. The user decided: follow it.

Not in this version: YouTube live streams (not supported for now), a non-YouTube site that answers 403, Twitch viewer reporting without a login (stays), server changes.

## Implementation Plan (plugin only, branch `test/room-sync`; plan kept outside the repo)
Six commits, saved as patches 0023 to 0028 outside the repo.
1. Remove cookies (all ways in and out, ChromeCookieUnlock download, texts; README too).
2. Bot check: `ResolveOnceAsync` reports it; one retry after 10 s; then `FailRoomLoad`. No older path, no hidden browser. SABR mode keeps its own path.
3. End of video: `EarlyEndToleranceMs` 15000; Loop; a friend loads the same link anew on a new load from the host.
4. One good jump: lead = last buffering + 0.5 s (2-8 s, 3 s unmeasured); ahead by up to 10 s only pause; 3 misses, then one try every 30 s; never wait over 15 s; no jump into the last 15 s, except after a host skip. A miss is judged at the first check after the 5 s gap.
5. Icon at the top of the name tag, changelog, memory bank.
6. Review fix: after a real host skip the last-15-s rule does not apply (`followSkip`): behind or more than 10 s ahead jumps directly, up to 10 s ahead pauses and waits.

Release: baseline 0 errors, 413 warnings (0.1.8.4 dev build). Ask before the push and before tag `testing_0.1.8.5`.

## Progress Tracking

**Overall Status:** In Progress - 85% (released as testing_0.1.8.5; built, tested once in the game; remaining test rows open)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 3.1 | Remove cookies | Implemented | 2026-12-16 | Not compiled yet |
| 3.2 | Bot check retry | Implemented | 2026-12-16 | Not compiled yet |
| 3.3 | End of video and Loop | Implemented | 2026-12-16 | Not compiled yet |
| 3.4 | One good jump | Implemented | 2026-12-16 | Not compiled yet |
| 3.5 | Icon above the name | Implemented | 2026-12-16 | Height needs a look in the game |
| 3.6 | GitHub build, code review, push, tag | Done | 2026-12-18 | Dev build 0 errors, 413 warnings; tag published 2026-12-16 |
| 3.7 | In-game test (table below) | In Progress | 2026-12-18 | Tested once; rows not ticked one by one. Tick `Note.txt` only after it passes |
| 3.8 | Follow a host skip near the end | Implemented | 2026-12-18 | In the released build; no test row confirmed yet |

## Test table (everyone on 0.1.8.5, Sync debug log ticked)
| Test | Expected |
|---|---|
| Play 30 s, 1 min and 2 min videos to the end in a room | Each plays once; no jump back at the end |
| Two videos in the queue | The second loads, waits for everyone, then starts |
| Host turns Loop on | The same video starts again for everyone, after waiting |
| Host loops a short video 5 times | Nobody drops out and the room never waits 60 s |
| A friend turns Loop on, also while disconnected | Nothing changes for the room, also after reconnecting |
| Host loops a YouTube link with a start time | It repeats from 0:00 |
| Host skips ahead and back several times | Each friend jumps once, stands still for a moment, then is in sync |
| Host skips to about 10 s before the end | Friends follow; the video then ends normally, without a jump back |
| Host skips back 5 s when about 5 s are left | Friends stand still for a moment, then continue together with the host |
| A friend presses Pause while standing still after a skip | It stays paused until they press Play |
| Cut a friend's internet in the middle for a short time | The friend comes back at the room's current time; the others keep playing |
| Old `cookies.txt` in the folder | Never read; YouTube, Twitch and an `.mp4` link still play |
| Copy cookie text to the clipboard | Nothing is saved |
| Bot check (only when it happens) | One retry after 10 s; otherwise the others start without waiting 60 s |
| Short and tall characters, with and without a title | Icon just above the name; loading circle, then check mark |
| Everyone exports the sync log | Shows each friend's difference to the room |

## Progress Log
### 2026-12-16
- Planned with the user; plan review approved (round 2).
- Built the five commits locally. Nothing compiled or pushed. Implemented only; code review and in-game test are not done.
- Not known: why one player feels 1-2 s off from the start (the new difference lines in the sync log should show it).
- Code review round 1 found one problem (a host skip near the end was not followed); fixed in a sixth commit. Not compiled or reviewed again.
### 2026-12-18
- Tested by the user's group. A finished video got stuck on the host's screen (no end event in the host's logs), and the host's video jumped back a little at the start. Follow-up: TASK004. Test table rows not ticked yet one by one.
- Facts: pushed; dev build 0 errors, 413 warnings; tag `testing_0.1.8.5` at `1ea8e4f` published 2026-12-16 (Testing Release run 49740148779). Status stays In Progress until the remaining test rows are checked.
