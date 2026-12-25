# TASK006 - Version 0.1.8.8: finer UI snapshot, subtitle box follows the TV, more lyric sources, end and Refresh fixes

**Status:** In Progress  
**Added:** 2026-12-21  
**Updated:** 2026-12-24

## For the human
- Goal: six small parts on top of 0.1.8.7: remove a command that did nothing, let the One line subtitle box follow the TV, add two lyric sources for YouTube Music links, stop a video that ended from starting again, give the video window a real Refresh and a Clear button, and measure the edge around things in front of the TV.
- Works: released as `testing_0.1.8.8` (dev build 0 errors, 406 warnings). In the game: the new lyrics work, and pressing Refresh twice keeps the place.
- Not right: the box that follows the TV shakes, and translation shows "429 Too Many Requests". Both are fixed in TASK007.
- Open: the tests with a friend.

## Original Request (summarised)
Approved plan (plan review round 3). The `/xmpupdate` command updated nothing; the One line subtitle box should sit on the TV; YouTube Music links should get more lyric sources; a friend's video that had just ended started again while waiting for the host; Refresh did not restart the player and was blocked on a locked TV; the dark edge around things in front of the TV needs a closer measurement.

## Parts (one commit each, in this order)
1. **Part 1, remove `/xmpupdate`:** `CommandManager.cs` and both `DependencyUpdateManager.cs` files deleted, the setup removed from `Plugin.cs`.
2. **Part 3, subtitle box follows the TV:** settings checkbox "Follow the TV" (Subtitles tab). Following starts only when the view is already One line. The box takes the TV's screen width (scale 0.4 to 2.0 for the text), sits on the TV's bottom edge, cannot be moved or resized while following. The free position is saved once and restored by one rule on every draw. `ApplyBoxSize` saves nothing while following; the font scale goes back to 1 for the controls. New `Plugin.TryGetCurrentTvScreenRect`.
3. **Part 4, more lyric sources:** BiniLyrics (new enum value 7, at the end so saved values keep their meaning; `FromConfig` now allows value 2) and the video's uploaded YouTube captions as sources for YouTube Music links. Auto order: Better Lyrics, QQ, Unison, BiniLyrics, YouTube Music, LRCLib, YouTube captions (Auto still takes the first timed result, else the first with text). Captions: uploaded tracks only, the track the caption dropdown would pick by default. README credit added. BiniLyrics hits are picked by timing, artist, name and a length within 10 s; the lyrics file is a TTML on lrc.red parsed with the existing parser.
4. **Part 5, an ended video is not started again:** `TryEnsurePlaybackStarted` returns when the player is Ended, the stream is not live and `PlayedMs > 0`; one sync log line per load. `EnsurePlaying` is unchanged.
5. **Part 6, Refresh and Clear:** Refresh = room reload + full player restart (live streams restart at 0, the volume is kept over the rebuild). Automatic refresh callers (media error retry, Spatial Audio checkbox) stay light. Kill becomes Clear (stop + clear playlist, for everyone). Refresh and Copy link work on a locked TV; Clear stays locked. The TV's on-screen bar is unchanged.
6. **Part 2, finer UI snapshot:** `/media uisnap` adds a "UISNAP fine" block: up to 3 edge cells, 64x64 px at 2 px steps, raw numbers on the middle row and column. Diagnostic only; the shader is untouched.

## Progress Tracking

**Overall Status:** In Progress - 80% (released as testing; tested in part; tests with a friend open)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 6.1 | Part 1: remove /xmpupdate | Implemented | 2026-12-21 | Not compiled |
| 6.2 | Part 3: subtitle box follows the TV | Implemented | 2026-12-21 | Not compiled; window font scale with fonts pushed by PushFont not checked |
| 6.3 | Part 4: BiniLyrics and YouTube captions | Implemented | 2026-12-21 | Not compiled; lrc.red terms of use not verified |
| 6.4 | Part 5: ended video not restarted | Implemented | 2026-12-21 | Not compiled |
| 6.5 | Part 6: Refresh and Clear | Implemented | 2026-12-21 | Not compiled |
| 6.6 | Part 2: finer UI snapshot | Implemented | 2026-12-21 | Not compiled; diagnostic only |
| 6.7 | Code review, fix round (second Refresh keeps its place) | Implemented | 2026-12-21 | Review approved; not compiled |
| 6.8a | GitHub build, push, tag | Completed | 2026-12-21 | Tag `testing_0.1.8.8` at `ef0a8d7` |
| 6.8 | In-game test (table below) | In Progress | 2026-12-24 | Tests with a friend open |

## Test table
| Test | Expected |
|---|---|
| Type `/xmpupdate` | Unknown command; plugin starts without errors |
| Subtitles, One line, tick "Follow the TV" | The box sits on the TV's bottom edge, scales with it, cannot be moved; untick: the box returns to where it was |
| Follow on, turn the camera so the TV leaves the screen or turn away | The box returns to its free position (no jump back and forth) |
| YouTube Music link with no lyrics from the older sources | BiniLyrics or the uploaded captions give timed lines; the credit row names BiniLyrics when it was used |
| Source dropdown | Lists Auto, Better Lyrics, QQ Music, Unison, BiniLyrics, YouTube Music lyrics, LRCLib, YouTube captions |
| Friend's video ends before the host's | It stays ended; it does not start from the beginning while waiting |
| Friend presses Refresh on a locked TV | Own video reloads; room sync follows; volume and mute kept |
| Clear (host / friend on a locked TV) | Host: stops and clears for everyone; friend: disabled |
| Jump tests from the 0.1.8.7 table (Refresh 5-20 s in, host skips back) | In sync after at most 3 jumps; log shows "Jump landed" |
| `/media uisnap name` in front of a name over the TV | The log has a "UISNAP fine" block |

## Still open
- The translation is missing after a plugin reload.
- The progress bar stops short of the end (VLC's clock stops early, the length is right; reason corrected 2026-12-25, fixed in 0.1.8.10, not tested). Cosmetic.
- The host's own skip also lands early; friends follow with one more jump.

## Progress Log
### 2026-12-21
- Built Parts 1, 3, 4, 5, 6, 2 as six commits, plus this memory bank commit. Nothing compiled, pushed or tested. Implemented only; code review and in-game test are not done.
- Checked in code and Dalamud source (not in the game): `WorldToScreen` with three arguments returns true for every point in front of the camera; `igSetWindowFontScale` is exported by cimgui in Dalamud 15.0.4.3. Not verified: the window font scale on fonts pushed with `PushFont`, the lrc.red terms of use, the BiniLyrics reply format in the field.

### 2026-12-21 (code review round 5)
- Code review approved with small notes. Fix round added as one commit: a second Refresh while the first reload still loads no longer starts the video at 0:00 (the restart remembers its start time and load number, only when the load number really changed; a queued restart is not queued twice). The stray doc comment above the ended-video log field is fixed. Not compiled, not tested.
- Test: alone, mid-video, press Refresh twice about 1 s apart: the video comes back at the same place; then play another video: it starts at its own beginning.

### 2026-12-24
- Release, checked on GitHub: dev build run 50735439649 (0 errors, 406 warnings) and `testing_0.1.8.8` at `ef0a8d7`, both on 2026-12-21.
- User's test: lyrics work; Refresh twice works; the subtitle box shakes while following the TV; translation shows 429. Tests with a friend (Refresh on a locked TV, skip back, end of a video, Clear) still open. The two problems are in TASK007.
