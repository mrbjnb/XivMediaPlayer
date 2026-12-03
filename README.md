> **Fork of [Sebane1/XivMediaPlayer](https://github.com/Sebane1/XivMediaPlayer) with YouTube fixes (2026-12).**
> Dalamud repo link for this fork: `https://raw.githubusercontent.com/mrbjnb/XivMediaPlayer/refs/heads/main/repo.json`
> (remove the original repo link and uninstall the original plugin first; switch back once the fixes are upstream).
>
> - **All platforms:** stop forcing yt-dlp's `player_js_variant=main`. Since YouTube's 2026-11-23 player it breaks
>   n-challenge solving (`a.addOnDisposeCallback is not a function` → "yt-dlp returned empty URL"); see yt-dlp/yt-dlp#18123.
> - **Wine/Proton only (Linux, Steam Deck):** use yt-dlp's unpacked build `yt-dlp_win.zip` instead of the one-file
>   `yt-dlp.exe`, which cannot start under Wine (`[PYI-…] Security validation failure: unexpected name of application's
>   home directory!`). Windows keeps the original behaviour.

Adds VRChat-like video players to FFXIV!
If you've ever played VRChat these video players behave very similar.

<img width="1918" height="1058" alt="image" src="https://github.com/user-attachments/assets/55d07c15-4732-4580-b10a-49de781ecce0" />

To place a screen, enter your interior furnishings menu and the video player placement controls will pop in!

Supports most popular video playback websites that are browser accessible without logging in.
Youtube, Twitch, Vimeo, RTSP, Image URLS, etc... full supported media site list is [here](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md)

Simply copy the video/image/music URL of your choice, click the paste icon in the video window UI, and the media will play!

For youtube video playback, installing the following browser plugin will let the video player use Youtube fully logged in and prevent rate limits/bot checks.

Chrome/Brave/Chromium:
https://chromewebstore.google.com/detail/vrcvideocacher-cookies-ex/kfgelknbegappcajiflgfbjbdpbpokge

Firefox:
https://addons.mozilla.org/en-US/firefox/addon/vrcvideocachercookiesexporter/

Repo Link
```
https://raw.githubusercontent.com/Sebane1/XivMediaPlayer/refs/heads/main/repo.json
```
Support discord:
https://discord.gg/rtGXwMn7pX
