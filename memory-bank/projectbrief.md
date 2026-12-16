# Project Brief

## Purpose
Dalamud plugin (C#, .NET 10) that plays video, audio and images on in-game TVs. Fork of Sebane1's XivMediaPlayer (github.com/mrbjnb/XivMediaPlayer) with:
- Linux/Wine fixes (the user plays under Wine): YouTube via yt-dlp, a YouTube helper fixed for Wine, H.264 preferred
- a lyrics and subtitles box with translation
- a watch-together client for the own sync server (github.com/mrbjnb/XivMediaPlayer-Server, folder `repos/server`)

Licence AGPL-3.0; keep the credit to Sebane1. Current work branch: `test/room-sync`. Normal release is still 0.1.7.9; testing release is 0.1.8.4.

## Scope
- TVs and media sync (watch together) on the own server. Nothing goes to Sebane1's server any more.
- Lyrics and subtitles: sources LRCLib, Better Lyrics, YouTube Music.

## Left out (switched off in `Networking/ServerFeatures.cs`)
Banners, venue settings, watch-party events, Discord login. Reason: scope is TVs and media sync only (user's decision, 2026-12-14).

## Message format
Written only in the server repo: [PROTOCOL.md](https://github.com/mrbjnb/XivMediaPlayer-Server/blob/main/PROTOCOL.md). Do not copy it here.
