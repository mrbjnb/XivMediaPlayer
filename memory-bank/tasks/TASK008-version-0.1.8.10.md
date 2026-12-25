# TASK008 - Version 0.1.8.10: no more freeze when a video can't play

**Status:** In Progress  
**Added:** 2026-12-25  
**Updated:** 2026-12-25

## For the human
- Goal: a YouTube video that can't play gives a chat message, never starts the hidden browser and never makes the room wait. On Linux the hidden browser never starts. The progress bar reaches the end.
- Works: committed. Parts 1-3 passed code review; Part 4 and the text fixes are not reviewed. Nothing is compiled or tested in the game.
- Blocked: code review of Part 4, then your OK to push for the GitHub build.
- Next decision: none yet.

## Original Request (summarised)
Approved plan (plan review round 2; plan kept outside the repo), after a freeze of the whole PC when a YouTube Music link gave no video.

## Thought Process
- The hidden browser (CefSharp) started for the unavailable video; the frame rate fell and the PC stalled. Running out of memory is possible, not proven.
- The browser never closes after use: about 2.7 GB was still held eight minutes later (measured under Wine).
- Probably the video was blocked for the VPN region (not proven).
- Decided by the user (2026-12-25): no hidden browser for YouTube, and none at all under Wine.
- The progress bar stopped short because VLC's clock stops early, not because the length is wrong (logs of 2026-12-25: the video played to its full length). Why VLC does this is only partly known.

## Implementation Plan
1. Part 1: "Video unavailable" stops after the first yt-dlp run (not for `/live/` links); no YouTube link reaches the browser or direct playback; the room is not kept waiting; under Wine other sites go straight to direct playback.
2. Part 2: Retry always shown, 15 s wait, ends the pause after Google's 429.
3. Part 3: "Automatic (Unison, then Google)" (saved number 0, as before), "Google Translate only" (3), DeepL (1), Microsoft (2).
4. Part 4 (added by the user 2026-12-25, plan review round 5): a display clock keeps counting in the last 15 s while pictures still arrive; only the bars, the time text and timed lyrics use it.

Not in this version: a browser outside the game, closing the browser on Windows after use, other sites that make the room wait up to 60 s, server changes.

## Progress Tracking

**Overall Status:** In Progress - 60% (implemented; review of Part 4, build and tests pending)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 8.1 | Unavailable video, no hidden browser | Implemented | 2026-12-25 | Not built |
| 8.2 | Retry button | Implemented | 2026-12-25 | Not built |
| 8.3 | Translation list | Implemented | 2026-12-25 | Not built |
| 8.4 | Code review of Parts 1-3 | Completed | 2026-12-25 | Approved, 3 small notes, fixed |
| 8.5 | Push, GitHub build (0 errors, at most 406 warnings), tag | Not Started | 2026-12-25 | Ask before each |
| 8.6 | In-game test (below) | Not Started | 2026-12-25 | |
| 8.7 | Progress bar to the end (Part 4) | Implemented | 2026-12-25 | Not built |
| 8.8 | Code review of Part 4 and the text fixes | Not Started | 2026-12-25 | |

## Test
- The same song on the same VPN: chat message, no freeze, no hidden browser and none of its helper programs from this plugin. Another VPN server and Refresh: it plays.
- In a room: the friend can go on without waiting for the player whose video failed.
- A normal YouTube link, a YouTube Music link and a direct .mp4 play as before.
- Retry: always there, 15 s wait, works right after a 429.
- Google Translate only: no "Translation: Unison" credit. Automatic: as in 0.1.8.9.
- A YouTube Music song to the end: bar and time reach the end with the picture. Pause with 4 s left: the bar stands still, no jump back. Skip back from the last seconds, also twice inside the last 15 s: the bar follows at once. Pause in the last 15 s, skip back while paused, play: the bar is not ahead. Refresh with about 10 s left: not ahead. Loop: the next round starts at 0:00. In a room: sync as before.

## Progress Log
### 2026-12-25
- Built the three parts as three commits, plus this memory bank commit. Implemented only; nothing compiled and no request sent to YouTube, Google or Unison.
- For YouTube links a sign-in, age limit, DRM or SABR error does free the room: `GetMetadata` and `ResolveStreamUrl` catch these errors and return null, so the load ends in Part 1's stop, which frees the room. For other sites the room can still wait up to 60 s.
- Code review of Parts 1-3 (`00b4d8a..70865c3`): approved, 3 small notes, fixed in a text commit (chat text also names YouTube's rate limit, not verified live).
- Added Part 4 (progress bar) as one code commit. Implemented only: not compiled, not code reviewed, not tested in the game.
