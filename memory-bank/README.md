# Memory Bank

The Memory Bank is the persistent project context for the XivMediaPlayer plugin fork. It is checked-in documentation, not runtime state. Based on GitHub's [memory-bank.instructions.md](https://github.com/github/awesome-copilot/blob/main/instructions/memory-bank.instructions.md) (`github/awesome-copilot`), with the changes below.

**This repo is public.** Never write character or friend names, house or room IDs, OwnerIds, player hashes, where people live, home-folder paths, log extracts, video links, keys, cookies or tokens into the memory bank.

## Structure

- `projectbrief.md`: purpose, scope, what is left out.
- `productContext.md`: who uses it and what a good watch-together evening is like.
- `systemPatterns.md`: how the parts fit; lasting design decisions with date and reason.
- `techContext.md`: versions, build, release, limits, debug aids, conventions.
- `activeContext.md`: current focus, open tasks, next steps.
- `progress.md`: what works, what is left, known issues.
- `tasks/_index.md`: task list grouped by status.
- `tasks/TASKID-taskname.md`: complete record of one task.

## Operating rules

1. Read `README.md`, `activeContext.md` and `tasks/_index.md` first, then only the files and task records the task needs. Do not load every file at startup (this differs from GitHub's version, which reads all files every time).
2. Keep facts short and check them against the code, `AGENTS.md` and the workflows. Keep the certainty wording ("likely, not proven", "most likely", "unknown", "source: notes").
3. When work changes the project state or a task's status, update the context files, the task record and `tasks/_index.md` together. Keep the status the same in the record and in the index.
4. For a routine update, look only at the affected records. Review all files only for **update memory bank** (a full audit).
5. No secrets, tokens or build artifacts.
6. **Size.** `activeContext.md` stays at about 80 lines and is rewritten, not appended to. `progress.md` has one line per item. Details belong in task records.
7. **No backup copies** (`.orig`, `.bak`, dated copies). Git is the history.
8. **For the human.** `activeContext.md` and each open task record start with a block of at most 5 lines in plain words: goal, what works, what is blocked and why, next decision.

## Task records

Filename `TASK###-taskname.md`. Format: title; Status, Added, Updated; Original Request; Thought Process; Implementation Plan; Progress Tracking (overall status with percentage, subtask table); dated Progress Log. Update the subtask table and the log together. Requests rebuilt from history are labelled "summarised" or "reconstructed", not shown as the user's words. A plan kept outside the repo is named "plan kept outside the repo"; do not write home-folder paths.

## Task commands

- **add task** / **create task**: new record in `tasks/`, thought process, plan, initial status, update `_index.md`.
- **update task [ID]**: open the record, add a dated log entry, update status and subtasks, update `_index.md`, fold new decisions into Thought Process.
- **show tasks [filter]**: filters `all`, `active` (In Progress), `pending`, `completed`, `blocked`, `recent` (last week). Show ID, name, status and percentage, updated date, next open subtask.
- **update memory bank**: full audit of every file; focus on `activeContext.md`, `progress.md` and `tasks/`.
