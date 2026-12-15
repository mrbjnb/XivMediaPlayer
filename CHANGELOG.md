# Changelog

Write the changes under `## <version>` before tagging a release. The release uses that part as its text.

## 0.1.8.4
- Fixed: YouTube videos failing to load for a friend (the plugin now waits until the link works)
- Fixed: a room video no longer starts early; it stays paused until everyone is ready or the host presses Play
- Fixed: clicking the very start of the seek bar goes to 0:00
- Fixed: after a skip, a lost connection could make the video continue from the old place
- New: Sync debug log (Settings → Advanced) with Export sync log

## 0.1.8.0
- New: Subtitles box
- YouTube Music: synced lyrics
- YouTube: captions (also auto-generated and auto-translated)
- Translation under each line

## 0.1.7.9
- Drawing debug log: off by default, checkbox in Settings → Advanced

## 0.1.7.8
- Fixed: ReShade colours and halos showing on world screens
- Fixed: TV glow (room light) almost invisible
- New: TV Glow Range setting (10–150 %)

## 0.1.7.7
- Fixed: world-screen flicker
- Fixed: game freezes when using the TV controls

## 0.1.7.6
- YouTube: prefers H.264 video
- Linux (Wine): fixed the YouTube helper

## 0.1.7.5
- Fixed: YouTube playback
- Linux (Wine): yt-dlp works
