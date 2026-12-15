# TASK001 - Create the memory bank

**Status:** In Progress  
**Added:** 2026-12-15  
**Updated:** 2026-12-15

## For the human
- Goal: AGENTS.md and a memory bank in both repos so a new session catches up fast.
- Works: both repos have the standard layout, documents only.
- Waiting on: your OK to push.
- Next decision: push now, or together with the 0.1.8.4 push.

## Original Request (summarised)
The user asked for an `AGENTS.md` and a memory bank in the plugin and server repos, public on GitHub, replacing long notes that sit outside Git. Later the user asked to fix wrong or unproven text, and then to rebuild the bank in the standard layout (GitHub's memory-bank instructions plus the user's own additions).

## Thought Process
- Facts were checked against the code and workflows; unproven ones keep their certainty wording.
- First layout was replaced by the standard files, because other projects and the builder skill expect them.
- Privacy: the repos are public, so no names, IDs, hashes, home paths, log extracts, video links, keys or cookies.
- The old Session notes stay outside the repo as history.

## Implementation Plan
- Write `AGENTS.md` (main folder, plugin, server).
- Write the memory-bank files and task records in both repos.
- Check no fact was lost, check privacy, amend the commit.
- Code review, then ask before any push. Plan kept outside the repo.

## Progress Tracking

**Overall Status:** In Progress - 95%

### Subtasks
| ID | Description | Status | Updated | Notes |
|----|-------------|--------|---------|-------|
| 1.1 | AGENTS.md in main folder, plugin, server | Complete | 2026-12-15 | |
| 1.2 | Memory bank in the standard layout | Complete | 2026-12-15 | Replaces the first three-file layout |
| 1.3 | Fact check against old files, privacy check | Complete | 2026-12-15 | |
| 1.4 | Code review | Complete | 2026-12-15 | Reviewed 2026-12-15; findings fixed |
| 1.5 | Push (user decides when) | Not Started | 2026-12-15 | Plugin push starts a dev build |

## Progress Log
### 2026-12-15
- Wrote the first version (a three-file layout), then corrected unproven wording and the playback description.
- Rebuilt in the standard layout; the three old files are removed.
- Code review done; fixed its findings (removed where people live, removed words that go false after the push, corrected the review status).
