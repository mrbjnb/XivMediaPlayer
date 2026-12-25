# TASK007 - Version 0.1.8.9: steady subtitle box, fewer 429s on translation

**Status:** In Progress  
**Added:** 2026-12-24  
**Updated:** 2026-12-25

## For the human
- Goal: the box that follows the TV stays steady, and YouTube Music songs get a translation even when Google refuses.
- Works: released as `testing_0.1.8.9`. In the game (user's report): the box is steady, translation works, the dark edge is no longer seen.
- Blocked: nothing.
- Open: Refresh on a locked TV and Clear, with a friend.

## Original Request (summarised)
Approved plan (plan review round 2; plan kept outside the repo), after the user's test of 0.1.8.8.

## Thought Process
- Box shaking: the TV is drawn with the previous frame's camera and the box was placed with the current one; the text size also changed a little every frame.
- 429: Google's free translation refuses the connection. Unison is asked first for YouTube Music songs; it also gets its translations from Google, so a new song can stay untranslated while both refuse. The sure way is a DeepL or Microsoft key.
- Decided by the user (2026-12-24): song lyrics may be sent to Unison for translation. The user was told what is sent (lyric lines, target language, plugin name, version and GitHub link, IP address), that Unison passes the lines to Google, and that it is set to keep them for about 5 years.

## Implementation Plan
1. Box: same camera matrix as the TV (only when saved in the previous frame); width and text size kept until the TV's width changes by more than 2%; centred on the TV's bottom edge, inside the game window; text clipped at this frame's place.
2. Translation: with Google chosen, YouTube Music songs go to Unison (`POST /translate`, whole song, at most 200 lines per request, no video ID), Google gets the rest; after a 429 no Google request for 10 to 60 minutes, then one retry; "Translation: Unison" credit. DeepL, Microsoft, captions of normal videos and saved settings unchanged.

## Progress Tracking

**Overall Status:** In Progress - 90% (tested in part; two tests with a friend open)

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 7.1 | Steady subtitle box | Implemented | 2026-12-24 | Compiles; not tested |
| 7.2 | Unison first, pause after 429 | Implemented | 2026-12-24 | Compiles; no request sent to Google or Unison |
| 7.3 | Code review | Completed | 2026-12-24 | Approved, no blocking findings |
| 7.4 | Push, GitHub build, tag | Completed | 2026-12-24 | Tag `testing_0.1.8.9` at `cde0f77` |
| 7.5 | In-game test (below) | In Progress | 2026-12-25 | Box, translation, skip back and end confirmed; locked-TV Refresh and Clear open |

## Test
- Follow the TV: stand still, walk, turn the camera fast. The box stays on the TV, the text does not flicker and is not cut. The size sliders still work.
- A Vietnamese song shows English, also after turning the plugin off and on. If both refuse, the short message shows and the original lines stay.
- Still open from 0.1.8.8, with a friend: Refresh on a locked TV, skip back, end of a video, Clear.

## Progress Log
### 2026-12-24
- Built the two parts as two commits, plus this memory bank commit. Implemented only.
- Checked in Unison's source (commit `3ca5e1d`): the request and reply fields of `/translate`, 200 lines and 500 characters per request, 503 when Google limits Unison.
- Code review approved (`ef0a8d7..cde0f77`). Left for a later version: a "Translation failed" message can show when a cancel and a Google error happen together.
- Pushed with the user's OK. Dev build run 51544592362: success, 0 errors, 406 warnings.
- Tagged with the user's OK. Testing Release run 51545246525: success, 0 errors, 406 warnings. Checked: pre-release with both zips and the changelog text; `repo.json` on `main` offers 0.1.8.9 as testing, normal version unchanged (0.1.7.9).
### 2026-12-25
- User's results: the box is steady, translation works, the dark edge is no longer seen.
- A friend's sync log: the skip back was followed, the ended video did not start again. Refresh on a locked TV and Clear are still open.
