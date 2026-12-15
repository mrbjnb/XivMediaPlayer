# TASK002 - Version 0.1.8.4: friend's videos fail, host's video does not stay paused

**Status:** Pending  
**Added:** 2026-12-15  
**Updated:** 2026-12-15

## For the human
- Goal: videos load for the friend; everyone's video stays paused until all are ready or the host presses Play.
- Works: nothing built yet (planned only).
- Blocked: needs plan approval in a separate session.
- Next decision: approve the plan, then approve the push and the tag `testing_0.1.8.4`.

## Original Request (summarised)
After testing 0.1.8.3 with one friend (both on 0.1.8.3), the user reported: the friend cannot load any video, the host's video starts without waiting, and no icon is seen above the friend. The user also asked to keep `/xllog` quiet (hence a separate "Sync debug log").

## Test results of 0.1.8.3 (2026-12-15)
- Friend: no video loads. HTTP 502 from the plugin's own relay at every load; VLC never opens the video. This disproves the earlier picture-size theory.
- Host: no lag when pasting, picture looks normal (confirmed by the host).
- Host: the video started without waiting; no icon over the friend (cause unknown).

## Thought Process (causes and certainty)
1. **Friend's video: 0.1.8.3 most likely uses the YouTube link too early (not proven).**
   - The relay answers 502 when its download of the video fails (`StreamProxy.cs`).
   - YouTube can refuse a new link at first (in our measurements, for the first second or two). yt-dlp reports this as `available_at` and waits for it before its own downloads ([yt-dlp PR 13980](https://github.com/yt-dlp/yt-dlp/pull/13980), [PR 14646](https://github.com/yt-dlp/yt-dlp/pull/14646)).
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
Not built. Four commits, saved as patches 0018 to 0021 outside the repo.
1. **"Sync debug log" checkbox** (Settings → Advanced, next to "Write drawing debug log"): copy the Subtitles "Debug log" pattern (in memory, at most 3000 lines, nothing to `/xllog`); new `Diagnostics/SyncDebug.cs`, setting `SyncDebugLog` (off by default); "Export sync log" button. Records link wait time and result, each load or phase, member-list changes (counts and matches nearby), pauses, repeated pauses, starts and reports to the server. Moves `[RoomSync] Jump` and `[Slow] OnFrameworkUpdate` lines out of `/xllog`. Never records links, names, player hashes, OwnerIds, headers or cookies.
2. **Wait until the link works** (`YtDlpManager.cs`, `Plugin.cs`): read `available_at`; for non-live YouTube videos request byte 0 of each stream link with the playback headers; on 403 retry every 0.5 s until `available_at` + 2 s (at least 5 s, at most 40 s after yt-dlp finished); any other answer stops waiting; a newer video cancels. Still 403: use the older path. Writes `Link ready after N.N s` to the sync debug log; the rare failure goes to `/xllog` as Information without link or headers.
3. **Keep the video paused while the room waits** (`PluginRoomSync.cs`): after the first `HoldForRoom`, call only `Pause()` again at most every 0.5 s while the room holds playback, no load is pending, `CanPause` is true and the video still plays; seek once when VLC is `Paused` and more than 1 s off; log each repeated pause with VLC's state, position, `CanPause` and whether VLC was busy.
4. **Two small fixes:** seek-bar click area at the start (clamp to 0-1, below 0.03 seek to exactly 0, keep the old area while the queue or history menu is open); set `_lastKnownTimeMs` in the `Time` setter of `MediaObject.cs` before seeking.

Not changed: the server, the picture size, `HasLoaded`, the yt-dlp helper (on hold), the 1.8 s freeze when the TV first appears.

Release: baseline run 49502530027 (0 errors, 413 warnings); ask before the push and before tag `testing_0.1.8.4`.

## Progress Tracking

**Overall Status:** Not Started - 0%

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 2.1 | Sync debug log checkbox | Not Started | 2026-12-15 | |
| 2.2 | Wait until the link works | Not Started | 2026-12-15 | |
| 2.3 | Keep the video paused while the room waits | Not Started | 2026-12-15 | |
| 2.4 | Seek-bar and skip fixes | Not Started | 2026-12-15 | |
| 2.5 | GitHub build, code review, push, tag | Not Started | 2026-12-15 | Ask before push and tag |
| 2.6 | In-game test (table below) | Not Started | 2026-12-15 | Tick `Note.txt` only after it passes |

## Test table (both players on 0.1.8.4, both tick "Sync debug log" first and export it after)
| Test | Expected |
|---|---|
| Friend pastes 3 different YouTube links | All play; sync log says `Link ready after ...`; no 502 in `/xllog` |
| Host pastes a link | Host's video stays paused until the friend is ready, then both start together |
| Host pastes a second link over a playing one | Same (this is the case that failed) |
| Host presses Play while waiting | Starts now; the friend jumps in |
| Host looks at the friend while waiting | Loading circle, then a check mark |
| Click the start of the seek bar once | Goes to 0:00 for both |
| Live stream and a direct `.mp4` link | Work as before |
| Checkbox off, play a video | No jump, pause, member or `[Slow]` lines in `/xllog` |

If the icon is still missing, the member line on the host decides: missing or 0 players → server or message handling; players but 0 matches nearby → the player ID comparison; players and matches → the drawing.

## Progress Log
### 2026-12-15
- Planned after the 0.1.8.3 test; recorded as Pending. Nothing built.
