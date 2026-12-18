# TASK004 - Version 0.1.8.6: notice the end of a video, better sync log, jump back with the host

**Status:** In Progress  
**Added:** 2026-12-18  
**Updated:** 2026-12-18

## For the human
- Goal: every video that runs to its end is followed by Loop, the next in the queue, or the room's stop, once. Friends jump back when the host skips back. The sync log can explain the host's small jump back at the start.
- Works: pushed; the dev build at `5c7f7cb` passed with 0 errors and 413 warnings (run 50206525056); released as `testing_0.1.8.6`. Tested once on 2026-12-18: every missing end was caught by rule A, but the picture stood still about 9 s at the end, and jumps landed 3-7 s early.
- Blocked: nothing here. The fixes for what the test showed are in TASK005 (0.1.8.7).
- Next step: the 0.1.8.7 test (TASK005). This task stays In Progress until it confirms the end handling.

## Original Request (summarised)
In the 0.1.8.5 test a finished video got stuck on the host's screen: Loop, the queue and the room's stop all wait for VLC's end event, and the host's logs show none. The host's video also jumped back a little at the start, cause unknown. The user decided on 2026-12-18: friends jump back when the host skips back and they are more than 3 s ahead; no sign of life from VLC for 30 s in the last 15 s of a video counts as ended.

## Thought Process (decisions and certainty)
1. **Safety net for the end** (all players, with or without a room). VLC 3.0.18 sends the end only after its output has emptied and can wait there; it still sends the same time about every 250 ms. Rule A: the same time repeats for what is left plus 3 s. Rule B: no time and no buffering event for 30 s. Raw `VlcState` Playing is required (VLC 3.0.18 never reports a Buffering state, and `PlaybackState` also counts Opening as playing). Never during a pause, a wait, a load or a start seek; each check restarts its clocks when a condition fails. One "end claimed" flag per `MediaObject`, so VLC's event and the safety net end a video only once.
2. **Why the end event is missing is not known.** Likely, not proven: VLC hangs while emptying its sound output under Wine. The new sync log lines show which case it is.
3. **Host's jump back at the start:** no fix, only log lines (every seek with its reason; the host's first 5 s after a start, every 250 ms).
4. **Skip back:** after a real skip back (timeline moved and the host's own position more than 1.5 s lower), a friend only pauses when less than 3 s ahead; otherwise they jump back. A host that only buffers does not go back. The 10 s limit stays for everything else.
5. **Connected fix:** a friend's video left to finish after the room stopped must not loop or share anything (`FollowRoomStop`).

Not in this version: a fix for the host's jump back at the start, the player who is 1-2 s off, the lyrics 429 error, a VLC update, server changes.

## Implementation Plan (plugin only, branch `test/room-sync`; plan kept outside the repo)
Four commits so far, after the six of 0.1.8.5.
1. Notice the end: safety net (`UpdateEndWatch`), claim flag, sync log lines for the end, the `FollowRoomStop` fix.
2. Sync log: every seek with its reason (`SeekToMs` and `MediaObject.SeekTo` take a reason), the host's first 5 s after a start.
3. Friends jump back when the host skips back (`RoomSyncSkipBackWaitOnlyMs` 3000).
4. Changelog `0.1.8.6` and memory bank.

Release: baseline 0 errors, 413 warnings (0.1.8.5 dev build). Ask before the push and before tag `testing_0.1.8.6`.

## Progress Tracking

**Overall Status:** In Progress - 85% (released as testing_0.1.8.6; tested once; the 0.1.8.7 test is next)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 4.1 | Notice the end of a video | Implemented | 2026-12-18 | Not compiled, not reviewed |
| 4.2 | Sync log: seeks with reason, host start | Implemented | 2026-12-18 | Not compiled, not reviewed |
| 4.3 | Friends jump back with the host | Implemented | 2026-12-18 | Not compiled, not reviewed |
| 4.4 | Changelog and memory bank | Implemented | 2026-12-18 | |
| 4.5 | GitHub build, code review, push, tag | Done | 2026-12-18 | Dev build 0 errors, 413 warnings; `testing_0.1.8.6` released |
| 4.6 | In-game test (table below) | In Progress | 2026-12-18 | Tested once (host and one friend); see the log. Tick `Note.txt` only after it passes |

## Test table (everyone ticks "Sync debug log" before the first video and exports at the end, without unticking it)
| Test | Expected |
|---|---|
| Host plays a short video to the end: alone, in a room, with Loop, with 2 in the queue | Each moves on once, at most about 3 s after the real end if VLC's event is missing (up to 18 s if VLC's time stops early). The log names how the end was noticed |
| Pause for 1 minute with 5 s left, then play | No end during the pause |
| Skip to 10 s before the end | Plays to the end, not cut off |
| A friend still loading while the host waits | No end during the wait |
| A friend with Loop on, the host's video ends | The friend does not restart the room |
| A friend with Loop on, the host presses Stop with under 3 s left | The friend's video finishes; the room stays stopped |
| Host skips back 10 s, then 5 s | Friends jump back, stand still for about 2-8 s, then are in sync |
| Host skips back 2 s | Friends only pause for a moment |
| Host skips back 5 s with about 5 s left | Friends jump directly and the video ends normally |
| Host watches three starts closely | The log has about 20 lines per start; note whether the picture, the sound or both went back |

## Still open
- Why the end event is missing: lines of type A mean VLC hangs while emptying its output, type B means it waits for data, "ignored" means the plugin dropped the event.
- If VLC's time stops more than 15 s before the end, the safety net does not act (the log line in the last 30 s would show it).
- Stopping a hung VLC runs in the background and may never finish, so some memory could stay in use per stuck video.
- The host's jump back at the start may not change VLC's time at all; then the cause is in the picture or sound output.

## Progress Log
### 2026-12-18
- Built commits 1-4 locally. Nothing compiled, pushed or tested. Implemented only; code review and in-game test are not done.
- Test result (host and one friend, sync logs exported). Works: every end that VLC did not report was caught by the safety net (rule A), and Loop and the room's stop followed each time, exactly once. The starts were smooth on the host, with no step back in VLC's time. Problems left, planned in TASK005: the host's picture stood still about 9 s at the end before Loop or Stop; a friend's jumps landed 3-7 s before the target; a faint dark smear around names in front of the TV. The host's small jump back at the start did not show in VLC's time.
