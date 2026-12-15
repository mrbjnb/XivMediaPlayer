# Progress

## What works
- Testing release 0.1.8.3 published (dev build 0 errors, 413 warnings).
- Host: no lag when pasting; picture looks normal (confirmed by the host, 2026-12-15).
- One yt-dlp run per link instead of four; byte-range check off the game thread, also for HLS recordings; VLC's visible picture size; whole video with black bars instead of zooming; a video that ends early continues.
- Room sync (hold, reconnect, jumps, clock sync, host ticks, member icons in the code) has existed since 0.1.8.2; the server side is deployed.
- Lyrics and subtitles box, YouTube captions and YouTube Music lyrics (testing).

## What is left
- TASK002 (0.1.8.4): sync debug log, wait until the YouTube link is accepted, repeat the room pause, seek-bar and skip fixes. Implemented locally (4 commits); GitHub build, code review and in-game test pending.
- Shared queue for the room (server first).
- Lag step 2: a helper process to start yt-dlp: on hold (0.1.8.2 froze the game four times per paste; no lag noticed in 0.1.8.3).
- Freeze of about 1.8 s when the TV first appears after entering a house.
- Other items: see `Note.txt` in the main folder.

## Known issues (0.1.8.3 test, 2026-12-15, host and one friend)
- Friend: no video loads; HTTP 502 from the plugin's own relay at every load, and VLC never opens the video. Likely cause, not proven: link used too early (see TASK002).
- Host: the video started without waiting for the friend; the pause most likely failed (see TASK002).
- Host: no loading icon seen over the friend's head; cause unknown.
- Untested in game beyond the above: everything else.
