# Product Context

## Who uses it
The user and a few friends in different parts of the world, watching videos together on an in-game TV, so travel time between players matters. The user plays on Linux under Wine. The user wants a translation line.

## What a good watch-together evening is like
Wishes the user stated (design notes, 2026-12-11 to 2026-12-15); in-game confirmation is still missing:
- The host pastes a link; it does not play at once. Everyone loads it paused, and it starts for everyone at the same moment when all have loaded. The host can press Play any time to start now (covers a stuck friend); late loaders jump to the right time.
- The host sees a small icon over each friend's head: loading circle, then a check mark, or an X if their load failed or the connection was lost. Friends see only "Waiting for everyone to load" and a loading circle on the TV screen.
- Someone who arrives mid-video loads it and jumps to the host's time; nobody else pauses.
- No automatic speed changes while playing. A friend more than 1 s off (checked every 2 s) makes one jump: stands still for a moment, then plays in sync. Small gaps of 1-2 s are fine.
- Nobody's account is ever used (no cookies).
- Pasting a link must not freeze the game (the user reported lag in 0.1.8.2; none in 0.1.8.3).
- Anyone in the area controls the video, unless a TV there is locked by someone else.

## Lyrics and subtitles
Synced lyrics for the song that is playing, with a translation under each line; a button to turn it on and a resizable font.
