# TASK005 - Version 0.1.8.7: shorter wait at the end, jumps that really land, names without glow

**Status:** Completed (tested in the game 2026-12-21; independent review of the code was done before the push)  
**Added:** 2026-12-19  
**Updated:** 2026-12-21

## For the human
- Goal: the host moves on about 3 s after a video's picture stops; a friend who is behind is in sync after at most 3 jumps; names in front of the TV have no dark smear.
- Works (tested in the game with 0.1.8.7): start together, drift under 0.5 s over a 29-minute video, pause, and the end: the host's safety net A ends the room 3 s after the clock stops, and the friend waits for the host's stop.
- Not tested: the jump landing, because the friend's Refresh was blocked on the locked TV. That is fixed in TASK006 (Part 6).
- Carried into 0.1.8.8 (TASK006): the jump tests, a video that ended must not start again (Part 5), Refresh and Clear buttons (Part 6).

## Original Request (summarised)
The 0.1.8.6 test (host and one friend) showed three problems: the end wait was too long (about 9 s), a friend's jumps landed 3-7 s before the target (every landing on a grid of about 7 s), and a dark smear around name letters over the TV (gone with UI culling off). The user decided to plan all three on 2026-12-18; the plan was approved in review round 2.

## Thought Process (decisions and certainty)
1. **End wait:** both ends stopped about 6 s before the length VLC reports; the friend's VLC also sent its end event at that point. Rule A therefore no longer adds "what is left": the time standing still for 3 s (time events still coming) in the last 15 s is enough. Rule B is unchanged.
2. **Jumps:** YouTube's fragmented MP4 is seeked to the start of a fragment, and while paused after a seek VLC reports the requested time, not the real one. So a jump now plays on, `MediaObject.TryGetLandedTime` reads the real time from the first two forward time events, and `UpdateRoomJumpLanding` then waits paused (ahead), or ends (in sync, or behind: the next jump goes further by the shortfall, up to 15 s). Only the judge in `ApplyRoomPlaying` counts misses. Likely, not proven: the extra audio input's own seek pulls everything back to the fragment start; the fix does not depend on it.
3. **Name glow:** the game draws a soft dark glow (alpha about 0.15-0.31) around name letters (letters 1.0). Rects covering at least 90 % of the screen get type 5; a pixel covered only by them fades its UI weight with smoothstep(0.35, 0.55, alpha). Real windows are unchanged. Thresholds rest on one snapshot.

Not in this version: the bar not reaching the end (cosmetic), the host's own skip landing early, server changes.

## Implementation Plan (plugin only, branch `test/room-sync`; plan kept outside the repo)
1. Shorter end wait (`UpdateEndWatch`).
2. Measure where a jump landed (`MediaObject.cs`, `PluginRoomSync.cs`, `Plugin.cs` `TogglePlayPause`).
3. Names without the faint glow (`DepthTestedRenderer.cs`, `UiCullProbe.cs`).
4. Changelog and memory bank.

Release: baseline 0 errors, 413 warnings. Ask before the push and before tag `testing_0.1.8.7`.

## Progress Tracking

**Overall Status:** Completed - 100% (jump landing not tested; carried into TASK006)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 5.1 | Shorter end wait | Implemented | 2026-12-19 | Not compiled, not reviewed |
| 5.2 | Jump landing | Implemented | 2026-12-19 | Not compiled, not reviewed |
| 5.3 | Names without glow | Implemented | 2026-12-19 | Not compiled, not reviewed; shader not seen running |
| 5.4 | Changelog and memory bank | Implemented | 2026-12-19 | |
| 5.5 | GitHub build, code review, push, tag | Done | 2026-12-21 | Pushed and tagged by the user |
| 5.6 | In-game test (table below) | Done, except jump landing | 2026-12-21 | Jump tests and name glow rows carried into TASK006 |

## Test table (everyone ticks "Sync debug log" before the first video and exports at the end)
| Test | Expected |
|---|---|
| Play a video to the end with Loop on, then without | The host moves on about 3 s after the picture stops |
| Host presses Refresh 5-20 s into a video | The friend is in sync after at most 3 jumps (usually 2); the log shows "Jump landed" |
| Friend presses Refresh in the middle | Same |
| Host skips back 10 s and 5 s | Friends jump back and are in sync after at most 3 jumps |
| Friend presses Pause right after a jump | The video pauses at once and stays paused |
| Friend's connection drops during a jump | The video keeps playing; nothing stays held |
| Pause for a minute with 5 s left | No end during the pause |
| Names in front of the TV (bright and dark video, loading card), Drawing debug log on, `/media uisnap name` | Sharp letters and outline, no dark smear; chat and windows over the TV look as before |

## Still open
- The host's own skip or seek also lands up to 7 s early; the host's next tick shows it and friends follow with one more jump. Not fixed.
- The bar ends about 6 s short (VLC's clock stops early, the length is right; reason corrected 2026-12-25, fixed in 0.1.8.10, not tested). Cosmetic.
- If the thin outline of the letters fades too, lower `NameGlowLow` after the in-game test.
- The grid size per video is unknown; the measured shortfall covers any size up to 15 s.
- A landing during a reconnect simply runs out after 15 s (harmless).

## Progress Log
### 2026-12-19
- Built commits 1-4 locally. Nothing compiled, pushed or tested. Implemented only; code review and in-game test are not done.
- Plan wording: "RefreshRoomHold treats the landing like a running wait". Not done: not needed. The early return in `ApplyRoomPlaying` covers it, and `UpdateRoomRepeatedHold` does nothing in phase playing without a start pending.
### 2026-12-21
- In-game test with 0.1.8.7: start together, drift under 0.5 s over a 29-minute video, pause, safety net A (room ends 3 s after the host's clock stops), friend waits for the host's stop: all fine. Jump landing not tested (friend's Refresh blocked). Closed; open items moved to TASK006.

### 2026-12-19 (later)
- Fix 1 after code review round 4 (READY TO PUSH): a landing that looks "not playing" is cancelled only after its first 1500 ms (`RoomSyncLandingStartGraceMs`), or at once when the user paused. VLC applies the `Resume()` after a seek a little later. Not compiled.
