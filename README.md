# XIVMediaPlayer (modified by NhaUwU)

Original project by Sebane1: https://github.com/Sebane1/XivMediaPlayer

This fork is made with the help of AI coding.

## Original README (Sebane1)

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

Support discord:
https://discord.gg/rtGXwMn7pX

## Features of this fork

- Works on Linux (Wine): YouTube playback, yt-dlp and the YouTube helper fixed for Wine
- YouTube: prefers H.264 video
- Fixed: world-screen flicker
- Fixed: game freezes when using the TV controls
- Fixed: ReShade colours and halos showing on world screens
- Fixed: TV glow (room light) almost invisible
- New setting: TV Glow Range (10–150 %)
- Lyrics (in testing): synced lyrics box with translation, Source choice, One line / Full lyrics view

## Repo link

```
https://raw.githubusercontent.com/mrbjnb/XivMediaPlayer/refs/heads/main/repo.json
```

## Credits

- XivMediaPlayer: https://github.com/Sebane1/XivMediaPlayer
- Dalamud: https://github.com/goatcorp/Dalamud
- yt-dlp: https://github.com/yt-dlp/yt-dlp
- yt-dlp-ChromeCookieUnlock: https://github.com/seproDev/yt-dlp-ChromeCookieUnlock
- bgutil-ytdlp-pot-provider: https://github.com/Brainicism/bgutil-ytdlp-pot-provider
- Deno: https://github.com/denoland/deno
- FFmpeg (BtbN builds): https://github.com/BtbN/FFmpeg-Builds
- VLC / LibVLCSharp: https://code.videolan.org/videolan/LibVLCSharp
- CefSharp: https://github.com/cefsharp/CefSharp
- NAudio: https://github.com/naudio/NAudio
- ImageSharp: https://github.com/SixLabors/ImageSharp
- Vortice.Windows: https://github.com/amerkoleci/Vortice.Windows
- Newtonsoft.Json: https://github.com/JamesNK/Newtonsoft.Json
- HidSharp: https://www.nuget.org/packages/HidSharp
- VRCVideoCacher: https://github.com/EllyVR/VRCVideoCacher
- VRCVideoCacher browser extension: https://github.com/clienthax/VRCVideoCacherBrowserExtension
- Better Lyrics: https://github.com/better-lyrics/better-lyrics
- Better Lyrics API: https://docs.betterlyrics.org
- Unison: https://unison.betterlyrics.org
- Braccato: https://github.com/better-lyrics/braccato
- LRCLib: https://lrclib.net
- YouTube Music: https://music.youtube.com
- Google Translate: https://translate.google.com
- DeepL: https://www.deepl.com
- Microsoft Translator: https://www.microsoft.com/translator
- Noto Sans CJK: https://github.com/notofonts/noto-cjk
- Claude (AI coding): https://claude.ai
