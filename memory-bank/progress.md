# Progress

## What works
- Testing release 0.1.8.8 (dev build 0 errors, 406 warnings): the new lyrics and pressing Refresh twice confirmed in the game.
- Testing release 0.1.8.4 published (dev build 0 errors, 413 warnings).
- Tested with three players (0.1.8.4): waiting for the YouTube link, pausing and the loading icon.
- Host: no lag when pasting; picture looks normal (confirmed by the host, 2026-12-15).
- One yt-dlp run per link instead of four; byte-range check off the game thread, also for HLS recordings; VLC's visible picture size; whole video with black bars instead of zooming; a video that ends early continues.
- Room sync (hold, reconnect, jumps, clock sync, host ticks, member icons in the code) has existed since 0.1.8.2; the server side is deployed.
- Lyrics and subtitles box, YouTube captions and YouTube Music lyrics (testing). 0.1.8.8 adds BiniLyrics and uploaded captions as sources for YouTube Music links.

## What is left
- TASK008 (0.1.8.10): no freeze when a video can't play, Retry button, translation list, progress bar to the end; implemented (Parts 1-3 reviewed), not built or tested.
- TASK007 (0.1.8.9): released as testing_0.1.8.9; steady box and translation confirmed in the game; locked-TV Refresh and Clear open.
- TASK006 (0.1.8.8): released as testing; the tests with a friend are open (including the jump tests not done in 0.1.8.7).
- TASK005 (0.1.8.7): tested in the game (start, drift, pause, end); jump landing not tested, carried into TASK006.
- TASK004 (0.1.8.6): tested once in the game; follow-ups in TASK005.
- TASK003 (0.1.8.5): released as testing_0.1.8.5 and tested once in the game; the follow-ups (end of video, skip back, sync log) are in TASK004.
- TASK002 (0.1.8.4): only the check mark icon is not confirmed.
- Shared queue for the room (server first).
- Lag step 2: a helper process to start yt-dlp: on hold (0.1.8.2 froze the game four times per paste; no lag noticed in 0.1.8.3).
- Freeze of about 1.8 s when the TV first appears after entering a house.
- Other items: see `Note.txt` in the main folder.

## Known issues (2026-12-25; first one addressed in 0.1.8.10, not tested)
- A YouTube video that could not play started the hidden browser, then the whole PC froze (cause not proven; out of memory possible).
- On Windows the hidden browser still stays open after use for other sites (about 2.7 GB measured under Wine).

## Known issues (0.1.8.8 test; fixed in 0.1.8.9, confirmed)
- The subtitle box shakes while following the TV.
- Google refuses the translation with "429 Too Many Requests".

## Known issues (0.1.8.4 test, 2026-12-16; fixes for the first four are in 0.1.8.5, not tested)
- Finished videos play again.
- A friend who is behind keeps jumping.
- One player got YouTube's bot check.
- Login cookies could be sent to other websites (seen in code, not checked on the network).
- One player feels 1-2 s off from the start; cause unknown.
- 0.1.8.5 test: a finished video got stuck on the host's screen (VLC's end event missing); the host's video jumps back a little at the start, cause unknown. 0.1.8.6 added a safety net (it caught every missing end) and log lines. Its test showed: the end wait is too long, jumps land 3-7 s early on YouTube files, a dark smear around names over the TV; fixes in 0.1.8.7, not tested.
- A non-YouTube site answers 403; not in 0.1.8.5.
