# System Patterns

## Solution layout
- `MediaPlayerCore/` (library): VLC playback (`MediaObject.cs`, `MediaManager.cs`), the local relay `StreamProxy.cs`, used when VLC cannot open a link directly, and `YtDlp/YtDlpManager.cs`, which runs yt-dlp to turn a page link into stream links.
- `XivMediaPlayer/` (the Dalamud plugin): UI (`Windows/`), game objects, TVs, lyrics, networking, and `Plugin.cs`.
- Original server code (`XivMediaPlayer.Server/`) is Sebane1's and no longer used by this fork; the fork's server is the separate repo `mrbjnb/XivMediaPlayer-Server`.

## Paste a link, in short
1. The user pastes a link; `Plugin.cs` resolves it with yt-dlp (`YtDlpManager.ResolveOnceAsync`: one run returns title, length, headers and stream links; if it fails, an older multi-run path is used).
2. For normal videos the plugin first checks whether the site supports byte ranges. If it does, VLC opens the stream link directly. If not, or if the check is refused, `StreamProxy` (a local HTTP relay) downloads the video and VLC opens the relay address. If that download fails, the relay answers HTTP 502. YouTube live streams normally open directly.
3. `MediaObject` (VLC) plays; frames are drawn on the TV.

## Watch-together (room) in short
- `Networking/RoomSyncClient.cs` keeps a WebSocket to the server for the area the player stands in, and syncs the clock (ping; lowest round trip of 8).
- `PluginRoomSync.cs` (partial `Plugin`) turns server `state` messages into actions:
  - New link: load it paused (`BeginRoomPendingLoad`), report `loaded` or `loadFailed` (60 s limit, `RoomSyncLoadTimeout`).
  - Waiting or paused room: hold the video paused (`HoldForRoom`, flag `_roomHoldsPlayback`). `HoldForRoom` returns at once if the video cannot pause, and `Pause()` does nothing while VLC is busy; nothing retries it.
  - `UpdateRoomSettle` gives a loaded video 3 s to confirm it is paused before reporting loaded.
  - Playing room: start at the scheduled time, jump if more than 1 s off (`RoomSyncJumpThresholdMs`).
  - Host: sends a tick every 2 s while playing (`UpdateRoomHostTick`) and sees status icons over nearby players' heads (matched by player hash).
- Only user actions reach the room; a private (local-only) video does not control it.

## Lasting decisions (date, decision, reason)
| Date | Decision | Reason |
|---|---|---|
| 2026-12-10 | Lyrics and subtitles box with translation; sources LRCLib, Better Lyrics, YouTube Music | User wants synced lyrics with a translation |
| 2026-12-14 | Own sync server (separate repo); plugin no longer talks to Sebane1's server | Instant push, ready tracking, shared start time |
| 2026-12-14 | Banners, venue settings, watch-party events and Discord login switched off (`ServerFeatures.cs`) | Scope is TVs and media sync only |
| 2026-12-14 | Keep VLC 3.0.18 for now | Stable VLC 3 is the only stable line; no evidence a newer 3.0.x reads time more exactly; an update would need a version check for existing users |
| 2026-12-15 | Jump to the host's time on the first check over 1 s off, check on every 2 s update | User's choice |
| 2026-12-15 | No automatic speed change while playing | User: speed fixing would ruin the video |
| 2026-12-15 | Only user actions reach the room; a private video does not control it | Review finding |
| 2026-12-15 | One yt-dlp run per link (`ResolveOnceAsync`) | Four runs froze the game four times under Wine |
| 2026-12-15 | Message format lives only in the server's `PROTOCOL.md` | One source of truth |
