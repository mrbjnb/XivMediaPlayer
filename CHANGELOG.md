# Changelog

Write the changes under `## <version>` before tagging a release. The release uses that part as its text.

## 0.1.8.10
- Fixed: a YouTube video that can't play (removed, or blocked in your region or by your VPN) now gives a chat message and the room does not wait for it. YouTube links never start the hidden browser any more, and on Linux it never starts at all
- Subtitles: the Retry button is always in the box's hover row, with a 15 s wait after a click. It also ends the pause after Google's "429 Too Many Requests"
- Translation service: "Automatic (Unison, then Google)" is what "Google Translate" did before and stays selected. New: "Google Translate only", which never asks Unison
- Fixed: the progress bar, the time and timed lyrics now run to the end of the video (they stopped 2-8 s early)

## 0.1.8.9
- Fixed: the subtitle box that follows the TV stays steady: it no longer shakes against the TV, the text no longer changes size all the time and is no longer cut while the box moves
- Translation: with Google chosen, YouTube Music songs are translated by Unison first, and Google gets only the lines Unison did not answer. After Google's "429 Too Many Requests" the plugin leaves Google alone for at least 10 minutes and then tries the song once more. A new song can still stay untranslated while both refuse

## 0.1.8.8
- Removed: the /xmpupdate command; it did not update anything
- Subtitles: the One line box can follow the TV (Settings → Subtitles → Follow the TV): it sits on the TV's bottom edge, as wide as the TV, and scales with it
- Lyrics: two more sources for YouTube Music links: BiniLyrics (lrc.red) and the video's uploaded YouTube captions
- Room sync: a friend's video that just ended no longer starts again from the beginning while waiting for the host
- Video window: Refresh now also restarts the player, and works on a locked TV (it only reloads your own video). Kill is replaced by Clear: it stops the video and clears the playlist for everyone. Copy link works on a locked TV
- Diagnostics: `/media uisnap` also measures the edge around things in front of the TV
- Refresh: pressing it again while the video is loading keeps your place.

## 0.1.8.7
- Fixed: after a video ends, Loop, the queue or the room's stop now follow about 3 s after the picture stops (it was about 9 s)
- Fixed: a friend who is behind is in sync after at most 3 jumps, also on videos whose jumps land too early. A jump now measures where it landed before it waits
- Fixed: the faint dark smear around names in front of the TV (UI culling)
- Changed: the sync debug log shows "Jump landed" lines and how long the time stood still at an end

## 0.1.8.6
- Fixed: a finished video no longer gets stuck. If VLC does not report the end, the plugin notices it itself, so Loop, the queue and the room's stop work
- Fixed: a friend whose room video was left to finish after the room stopped no longer restarts it with Loop
- Changed: when the host skips back, friends who are more than 3 s ahead jump back too
- Changed: the sync debug log shows every seek with its reason, how each video's end was noticed, and the host's first 5 s after a start

## 0.1.8.5
- Removed: the plugin no longer reads, saves or sends cookies, and it ignores your own yt-dlp config file
- Fixed: finished videos playing again
- Fixed: the Loop button works again (in a room, the host's button counts). If you switched it on earlier, your videos now repeat
- Fixed: repeated small jumps when a friend is behind
- Changed: when YouTube asks for a bot check, the plugin waits and tries once more
- Changed: the status icon is just above the name
- Known: YouTube live streams and videos that need an account may not play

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
