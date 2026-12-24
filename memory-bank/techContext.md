# Tech Context

## Versions (from the project files)
- `XivMediaPlayer.csproj`: `Dalamud.NET.Sdk/15.0.0`, target `net10.0-windows7.0`, x64, `win-x64`.
- `MediaPlayerCore.csproj`: LibVLCSharp 3.9.0, VideoLAN.LibVLC.Windows 3.0.18 (kept on purpose, see `systemPatterns.md`).
- yt-dlp (with a Deno helper and a PO-token provider for YouTube), FFmpeg, CefSharp (see README credits).
- Runs under Wine on the user's Linux PC. Wine starts a program with `fork()`; this likely explains the game freezes at each yt-dlp start (not profiled in the game itself).

## Build and release (GitHub Actions only; never on the user's PC)
- Decided 2026-12-11: compile only on GitHub Actions, because local builds lagged the user's PC (short on memory and disk).
- No automated plugin tests exist. Baseline: dev build run 50735439649, 0 errors, 406 warnings. A change must not add errors or warnings.
- Push to `test/**`: `Test build (dev plugin)` makes a zip for a Dalamud dev plugin (no release, no `repo.json` change).
- Tag `testing_<version>`: `Testing Release` publishes a test version and updates `repo.json`. A tag without `testing_` is a normal release (`release.yml`). Write release text under `## <version>` in `CHANGELOG.md` first.
- Testing release 0.1.8.4 = tag `testing_0.1.8.4` = `737f305`. Normal release is 0.1.7.9.
- Ask before any push and before any tag. A push to a `test/**` branch starts a dev build, so it can wait and go with the next change.
- Plugin changes needing a server change: server first (its `main` deploys on every push).

## Debug aids
- Subtitles "Debug log" (Settings): in-memory lines, export button (`Lyrics/SubtitlesDebug.cs`).
- "Write drawing debug log" (Settings → Advanced).
- `/xllog` shows Dalamud's log; keep it quiet: warnings, errors and a few lines per video. `[RoomSync]` and `[Slow]` lines come from this plugin.

## Conventions
- Commits: author `mrbjnb`, Claude as co-author; separate commits per topic.
- `AGENTS.md` only, no `CLAUDE.md`: Claude Code 2.1.277 or later reads `AGENTS.md` by itself when no `CLAUDE.md` exists in the folder or above it.
- Old notes (`Session notes - ...`, "START HERE" plan) are history; they sit outside the repo.
- Memory bank is public on GitHub in both repos (user's decision, 2026-12-15); see `README.md` for what must not be written.

## Not verified
Most room behaviour in the real game; see `progress.md`.
