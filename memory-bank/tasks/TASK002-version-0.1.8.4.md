# TASK002 - Version 0.1.8.4: friend's videos fail, host's video does not stay paused

**Status:** In Progress  
**Added:** 2026-12-15  
**Updated:** 2026-12-16

## For the human
- Goal: videos load for the friend; everyone's video stays paused until all are ready or the host presses Play.
- Works (tested with three players): waiting for the link, pausing, the loading icon. Released as `testing_0.1.8.4`.
- Open: the check mark icon is not confirmed yet.
- Next decision: none here; the check mark is looked at in the 0.1.8.5 test (TASK003).

## Original Request (summarised)
After testing 0.1.8.3 with one friend (both on 0.1.8.3), the user reported: the friend cannot load any video, the host's video starts without waiting, and no icon is seen above the friend. The user also asked to keep `/xllog` quiet (hence a separate "Sync debug log").

## Test results of 0.1.8.3 (2026-12-15)
- Friend: no video loads. HTTP 502 from the plugin's own relay at every load; VLC never opens the video. This disproves the earlier picture-size theory.
- Host: no lag when pasting, picture looks normal (confirmed by the host).
- Host: the video started without waiting; no icon over the friend (cause unknown).

## Thought Process (causes and certainty)
1. **Friend's video: 0.1.8.3 most likely uses the YouTube link too early (not proven).**
   - The relay answers 502 when its download of the video fails (`StreamProxy.cs`).
   - In the code, a working link normally does not use the relay: the range check (`SupportsUpstreamByteRanges`) returns false on any refusal such as 403, then the relay downloads once into a cache (`DownloadAsync`) and keeps a failure, so every later request gets 502 and retrying never helps. The log does not show which error it was.
   - YouTube can refuse a new link at first (in our measurements, for the first second or two). yt-dlp reports this as `available_at` and waits for it before its own downloads, but not with `-j` ([yt-dlp PR 13980](https://github.com/yt-dlp/yt-dlp/pull/13980), [PR 14646](https://github.com/yt-dlp/yt-dlp/pull/14646)). Without ads `available_at` is only the time of extraction, so the 5 s minimum does the real work.
   - Measured without cookies: in 2 of 2 first-request checks a new link gave 403 at 0.3-0.4 s and worked by 1.9 s; in 4 more runs video and audio both worked after 0.7-1.8 s.
   - 0.1.8.2 ran yt-dlp again after getting the link, which probably hid the delay. The single run in 0.1.8.3 (`36fabed`) removed it.
   - The friend's log does not show the 403 itself. Why the host is not affected is unknown (slower yt-dlp exit under Wine, or cookies).
2. **Host's video: the pause is tried only once.**
   - The server most likely waited (worked out from timings, not from a server log; checked for one load): the friend was still loading and the saved position fits a start at the host's Play click.
   - For two loads the host reported "loaded" about 3 s after the picture started. That matches the 3 s limit for "could not confirm it is paused" (`UpdateRoomSettle`), so the video probably kept playing on the host's screen.
   - `HoldForRoom` (`PluginRoomSync.cs`) calls `Pause()` once, and `Pause()` does nothing while VLC is busy. Nothing tries again. Why the pause failed is not logged.
3. **Missing icon: cause unknown.** Code, message format and server look right; no drawing error is logged. The new sync debug log will show what the host receives.
4. **Server: no change needed.** Nothing found points to it; change it only if the new log lines say so.

## Implementation Plan (plugin only, branch `test/room-sync`; plan kept outside the repo)
Built as four local commits (not pushed), saved as patches 0018 to 0021 outside the repo.
1. **"Sync debug log" checkbox** (Settings → Advanced, next to "Write drawing debug log"): copy of the Subtitles "Debug log" pattern (in memory, at most 3000 lines, nothing to `/xllog`); `Diagnostics/SyncDebug.cs`, setting `SyncDebugLog` (off by default, applied at plugin start); "Export sync log" button. Records link wait time and result, each load or phase, member-list changes (counts and matches nearby), every `HoldForRoom` call (VLC state, position, `CanPause`, busy, pause sent), starts and reports to the server. `[RoomSync] Jump` and `[Slow] OnFrameworkUpdate` moved out of `/xllog`. `IsVlcBusy` is public. Never records links, names, player hashes, OwnerIds, headers or cookies.
2. **Wait until the link works** (`YtDlpManager.cs`, `StreamProxy.cs`, `Plugin.cs`): `available_at` read as `double?`; for non-live YouTube videos, `WaitForStreamLinksAsync` asks for byte 0 of each stream link (`StreamProxy.ProbeFirstByteStatusAsync`, same headers as the relay, 10 s per request); 403: again every 0.5 s until `available_at` + 2 s (at least 5 s, at most 40 s); any other answer or error stops the wait; a newer video or closing the plugin cancels. Still 403: the single-run result is cleared like the live case and the older path runs. Writes `Link ready after N.N s` to the sync log; the rare failure goes to `/xllog` as Information, without link or headers. Known limit: a room load has 60 s; long ads plus the older path can exceed it (rare, accepted).
3. **Keep the video paused while the room waits** (`PluginRoomSync.cs`, `UpdateRoomRepeatedHold`): after the first `HoldForRoom`, call only `Pause()` again every 0.5 s. All five conditions: (1) the room holds playback, and for phase `playing` also a start is pending; (2) connected; (3) not resolving, no load pending, video loaded (`HasLoaded`); (4) `CanPause`; (5) 0.5 s since the last attempt. VLC `Playing`: only `Pause()` and `_roomPausedByRoom = true`. VLC `Paused` and more than 1 s off: one seek per load, phase and room position (`SeekToMs(..., syncToServer: false, userInitiated: false)`), not while the user's own seek waits for the server. Every repeat is logged in the sync log.
4. **Two small fixes:** seek-bar click area (x above 0.31 up to 0.60, y 0.885-0.935, clamp 0-1, below 0.03 goes to exactly 0; the old area stays while the queue or history menu is open); `_lastKnownTimeMs` set in the `Time` setter of `MediaObject.cs` before seeking.

Not changed: the server, the picture size, `HasLoaded`, the relay's cache, the yt-dlp helper (on hold), the 1.8 s freeze when the TV first appears.

Release: baseline run 49502530027 (0 errors, 413 warnings); required: 0 errors, at most 413 warnings. Ask before the push and before tag `testing_0.1.8.4`. `CHANGELOG.md` has a `## 0.1.8.4` section.

## Progress Tracking

**Overall Status:** In Progress - 90% (released and tested; check mark not confirmed)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 2.1 | Sync debug log checkbox | Released | 2026-12-16 | Built in `testing_0.1.8.4` |
| 2.2 | Wait until the link works | Released | 2026-12-16 | Built in `testing_0.1.8.4` |
| 2.3 | Keep the video paused while the room waits | Released | 2026-12-16 | Built in `testing_0.1.8.4` |
| 2.4 | Seek-bar and skip fixes | Released | 2026-12-16 | Built in `testing_0.1.8.4` |
| 2.5 | GitHub build, push, tag | Completed | 2026-12-15 | 0 errors, 413 warnings; code review not recorded here |
| 2.6 | In-game test (table below) | Partly done | 2026-12-16 | Check mark not confirmed |

## Test table (both players on 0.1.8.4, both tick "Sync debug log" first and export it after)
| Test | Expected |
|---|---|
| Friend pastes 3 different YouTube links | All play; sync log says `Link ready after ...`; no 502 in `/xllog` |
| Host pastes a link | Host's video stays paused until the friend is ready, then both start together |
| Host pastes a second link over a playing one | Same (this is the case that failed) |
| Host presses Play while waiting | Starts now; the friend jumps in |
| Host pauses, then clicks another place on the seek bar | Both stay paused at the new place; the bar does not jump back |
| Host looks at the friend while waiting | Loading circle, then a check mark |
| Click the start of the seek bar once | Goes to 0:00 for both |
| Live stream and a direct `.mp4` link | Work as before |
| Checkbox off, play a video | No jump, pause, member or `[Slow]` lines in `/xllog` |

If the icon is still missing, the member line on the host decides: missing or 0 players → server or message handling; players but 0 matches nearby → the player ID comparison; players and matches → the drawing.

## Progress Log
### 2026-12-15
- Planned after the 0.1.8.3 test; recorded as Pending. Plan review passed.
- Built the four commits locally (sync debug log; link wait; repeated pause; seek-bar and skip fixes), changed `CHANGELOG.md` and this memory bank. Nothing compiled or pushed: the build runs on GitHub after the push. Implemented only; code review and in-game test are not done.

### 2026-12-15 (release)
- Pushed; dev build 0 errors, 413 warnings; testing release `testing_0.1.8.4` published.

### 2026-12-16
- Test with three players: waiting for links, pausing and the loading icon work. The check mark is not confirmed.
- New problems (finished videos play again, repeated jumps, bot check, cookies) moved to TASK003.
