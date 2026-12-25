# System Patterns

## Solution layout
- `MediaPlayerCore/` (library): VLC playback (`MediaObject.cs`, `MediaManager.cs`), the local relay `StreamProxy.cs`, used when VLC cannot open a link directly, and `YtDlp/YtDlpManager.cs`, which runs yt-dlp to turn a page link into stream links.
- `XivMediaPlayer/` (the Dalamud plugin): UI (`Windows/`), game objects, TVs, lyrics, networking, and `Plugin.cs`.
- Original server code (`XivMediaPlayer.Server/`) is Sebane1's and no longer used by this fork; the fork's server is the separate repo `mrbjnb/XivMediaPlayer-Server`.

## Paste a link, in short
1. No cookies or accounts are used anywhere; yt-dlp always starts with `--ignore-config`.
   The user pastes a link; `Plugin.cs` resolves it with yt-dlp (`YtDlpManager.ResolveOnceAsync`: one run returns title, length, headers and stream links; if it fails, an older multi-run path is used).
2. For normal videos the plugin first checks whether the site supports byte ranges. If it does, VLC opens the stream link directly. If not, or if the check is refused, `StreamProxy` (a local HTTP relay) downloads the video and VLC opens the relay address. If that download fails, the relay answers HTTP 502. YouTube live streams are not supported for now.
3. `MediaObject` (VLC) plays; frames are drawn on the TV.

## Watch-together (room) in short
- `Networking/RoomSyncClient.cs` keeps a WebSocket to the server for the area the player stands in, and syncs the clock (ping; lowest round trip of 8).
- `PluginRoomSync.cs` (partial `Plugin`) turns server `state` messages into actions:
  - New link: load it paused (`BeginRoomPendingLoad`), report `loaded` or `loadFailed` (60 s limit, `RoomSyncLoadTimeout`).
  - Waiting or paused room: hold the video paused (`HoldForRoom`, flag `_roomHoldsPlayback`). `HoldForRoom` returns at once if the video cannot pause, and `Pause()` does nothing while VLC is busy; nothing retries it.
  - `UpdateRoomSettle` gives a loaded video 3 s to confirm it is paused before reporting loaded.
  - Playing room: start at the scheduled time. A friend more than 1 s off (`RoomSyncJumpThresholdMs`) jumps ahead while playing, reads where VLC really landed (`TryGetLandedTime`, `UpdateRoomJumpLanding`), then waits paused until the room gets there (`UpdateRoomJumpWait`); in sync ends it, behind makes the next jump go further by the shortfall. Misses are counted only in `ApplyRoomPlaying`.
  - A friend more than 1 s off jumps; after a real skip back of the host a friend only pauses when under 3 s ahead (`RoomSyncSkipBackWaitOnlyMs`), otherwise jumps back. A host skip is also followed in the last 15 s.
  - Loop: only the host's moves the room (a new load of the same link); a friend loads it anew.
  - Host: sends a tick every 2 s while playing (`UpdateRoomHostTick`) and sees status icons over nearby players' heads (matched by player hash).
- End of a video: VLC's end event, or the safety net (`UpdateEndWatch`, every player) when VLC hangs: the time standing still for 3 s with time events still coming, or no sign of life for 30 s in the last 15 s. Raw `VlcState` Playing only; one claim per `MediaObject` (`TryClaimEnd`) so it ends once.
- Only user actions reach the room; a private (local-only) video does not control it.

## Lasting decisions (date, decision, reason)
| Date | Decision | Reason |
|---|---|---|
| 2026-12-10 | Lyrics and subtitles box with translation; sources LRCLib, Better Lyrics, YouTube Music | User wants synced lyrics with a translation |
| 2026-12-14 | Own sync server (separate repo); plugin no longer talks to Sebane1's server | Instant push, ready tracking, shared start time |
| 2026-12-14 | Banners, venue settings, watch-party events and Discord login switched off (`ServerFeatures.cs`) | Scope is TVs and media sync only |
| 2026-12-14 | Keep VLC 3.0.18 for now | Stable VLC 3 is the only stable line; no evidence a newer 3.0.x reads time more exactly; an update would need a version check for existing users |
| 2026-12-15 | Correct a friend on the first check over 1 s off, check on every 2 s update | User's choice |
| 2026-12-16 | One jump ahead, buffer paused, start with the room (replaces the jump to the host's exact time) | The video buffered after each jump and was behind again |
| 2026-12-19 | A jump measures where it landed, then waits (replaces pause, seek, wait for the target) | VLC lands up to 7 s early on YouTube files and shows the requested time while paused |
| 2026-12-19 | Name-tag-only pixels over the TV fade the UI weight (smoothstep 0.35-0.55) | The game's soft glow around letters showed as a smear on the lighter TV |
| 2026-12-16 | No cookies or accounts | Nobody's account may be put at risk |
| 2026-12-18 | A friend more than 3 s ahead jumps back when the host skips back | User's decision; the 10 s pause-only limit stays otherwise |
| 2026-12-18 | No sign of life from VLC for 30 s in the last 15 s of a video counts as ended | User's decision; VLC's end event can be missing |
| 2026-12-15 | No automatic speed change while playing | User: speed fixing would ruin the video |
| 2026-12-15 | Only user actions reach the room; a private video does not control it | Review finding |
| 2026-12-15 | One yt-dlp run per link (`ResolveOnceAsync`) | Four runs froze the game four times under Wine |
| 2026-12-15 | Message format lives only in the server's `PROTOCOL.md` | One source of truth |
| 2026-12-24 | Song lyrics of YouTube Music links may be sent to Unison for translation (Automatic chosen); captions of normal videos are not | User agreed; Google refuses with 429 |
| 2026-12-25 | No hidden browser for YouTube links, and none at all under Wine | The PC froze after it started once, and it never closes after use; user's decision |
