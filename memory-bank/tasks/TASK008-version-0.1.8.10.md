# TASK008 - Version 0.1.8.10: no more freeze when a video can't play

**Status:** In Progress  
**Added:** 2026-12-25  
**Updated:** 2026-12-25

## For the human
- Goal: a YouTube video that can't play gives a chat message, never starts the hidden browser and never makes the room wait. On Linux the hidden browser never starts.
- Works: implemented and committed. Not built, not reviewed, not tested.
- Blocked: waiting for code review, then your OK to push for the GitHub build.
- Next decision: none yet.

## Original Request (summarised)
Approved plan (plan review round 2; plan kept outside the repo), after a freeze of the whole PC when a YouTube Music link gave no video.

## Thought Process
- The hidden browser (CefSharp) started for the unavailable video; the frame rate fell and the PC stalled. Running out of memory is possible, not proven.
- The browser never closes after use: about 2.7 GB was still held eight minutes later (measured under Wine).
- Probably the video was blocked for the VPN region (not proven).
- Decided by the user (2026-12-25): no hidden browser for YouTube, and none at all under Wine.

## Implementation Plan
1. Part 1: "Video unavailable" stops after the first yt-dlp run (not for `/live/` links); no YouTube link reaches the browser or direct playback; the room is not kept waiting; under Wine other sites go straight to direct playback.
2. Part 2: Retry always shown, 15 s wait, ends the pause after Google's 429.
3. Part 3: "Automatic (Unison, then Google)" (saved number 0, as before), "Google Translate only" (3), DeepL (1), Microsoft (2).

Not in this version: the progress bar at the end of a video, a browser outside the game, closing the browser on Windows after use, other sites that make the room wait up to 60 s, server changes.

## Progress Tracking

**Overall Status:** In Progress - 50% (implemented; review, build and tests pending)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 8.1 | Unavailable video, no hidden browser | Implemented | 2026-12-25 | Not built |
| 8.2 | Retry button | Implemented | 2026-12-25 | Not built |
| 8.3 | Translation list | Implemented | 2026-12-25 | Not built |
| 8.4 | Code review | Not Started | 2026-12-25 | |
| 8.5 | Push, GitHub build (0 errors, at most 406 warnings), tag | Not Started | 2026-12-25 | Ask before each |
| 8.6 | In-game test (below) | Not Started | 2026-12-25 | |

## Test
- The same song on the same VPN: chat message, no freeze, no hidden browser and none of its helper programs from this plugin. Another VPN server and Refresh: it plays.
- In a room: the friend can go on without waiting for the player whose video failed.
- A normal YouTube link, a YouTube Music link and a direct .mp4 play as before.
- Retry: always there, 15 s wait, works right after a 429.
- Google Translate only: no "Translation: Unison" credit. Automatic: as in 0.1.8.9.

## Progress Log
### 2026-12-25
- Built the three parts as three commits, plus this memory bank commit. Implemented only; nothing compiled and no request sent to YouTube, Google or Unison.
- Seen in code, left as it is: when yt-dlp reports sign-in or age limit, DRM, or the SABR hint, the plugin shows its message and returns early, so the room still waits up to 60 s.
