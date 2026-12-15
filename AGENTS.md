# AGENTS.md: XivMediaPlayer plugin (fork)

**Read `memory-bank/README.md`, `memory-bank/activeContext.md` and `memory-bank/tasks/_index.md` first**, then only what the task needs. **Update the bank after each task**, as its README says.

## Purpose

Dalamud plugin (C#, .NET 10, Windows build run under Wine on the user's Linux PC) that plays video, audio and images on in-game TVs.
Fork of Sebane1's XivMediaPlayer with: Linux/Wine fixes, YouTube via yt-dlp, a lyrics and subtitles box, and a
watch-together client that talks to the own sync server (github.com/mrbjnb/XivMediaPlayer-Server, folder `repos/server`).
Current work branch: `test/room-sync`. Licence AGPL-3.0; keep the credit to Sebane1.

## Main files

| Path | What |
|---|---|
| `XivMediaPlayer/Plugin.cs` | Plugin entry, play/paste flow, TVs, drawing (very large) |
| `XivMediaPlayer/PluginRoomSync.cs` | Watch-together room logic (partial class of `Plugin`) |
| `XivMediaPlayer/Networking/RoomSyncClient.cs` | WebSocket client and clock sync |
| `XivMediaPlayer/Networking/ServerFeatures.cs` | Default server address; switches for removed features |
| `XivMediaPlayer/Windows/` | ImGui windows (`SettingsWindow.cs`, `VideoWindow.cs`, `LyricsWindow.cs`, ...) |
| `XivMediaPlayer/Lyrics/` | Lyrics and subtitles sources |
| `XivMediaPlayer/Diagnostics/` | Debug helpers |
| `MediaPlayerCore/` | Playback: `MediaObject.cs` (VLC), `StreamProxy.cs` (local relay), `YtDlp/YtDlpManager.cs` |
| `CHANGELOG.md` | Write the changes under `## <version>` before tagging a release; the release uses it as text |
| `.github/workflows/` | `test-build.yml`, `test_release.yml`, `release.yml`, `dotnet.yml` |

## Message format

Written only in the server repo: [PROTOCOL.md](https://github.com/mrbjnb/XivMediaPlayer-Server/blob/main/PROTOCOL.md). Do not copy it here.

## Build and test

- **Build only on GitHub Actions**, never on the user's PC. There are no automated plugin tests.
- Push to a `test/**` branch: `Test build (dev plugin)` makes a zip for a Dalamud dev plugin. Baseline: 0 errors, 413 warnings (run 49502530027); a change must not add errors or warnings.
- Tag `testing_<version>`: `Testing Release` publishes a test version (updates `repo.json`). Tag without `testing_`: normal release.
- Check results in the game with the user; tick `Note.txt` items (main folder) only after the in-game test.

## Rules

- **Ask before any push and before any tag.** A push to `test/**` starts a dev build, so it can wait and go with the next change.
- Plugin changes needing a server change: server first (see the server repo's rules; its `main` deploys on every push).
- Keep `/xllog` quiet: warnings, errors and a few lines per video only; debug detail goes to an in-memory debug log.
- The repo is public. Never write character or friend names, house or room IDs, OwnerIds, player hashes, where people live, home-folder paths, log extracts, video links, keys or cookies into code, logs, commits or `memory-bank/`.
- Commits: author `mrbjnb`, Claude as co-author. Separate commits per topic.
- Short, simple answers to the user.
