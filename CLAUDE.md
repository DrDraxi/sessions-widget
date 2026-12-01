# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

SessionsWidget is a Windows taskbar widget that shows how many local Claude Code sessions are working, ready (finished a turn you haven't seen, or need you) and idle. Hovering a group expands a flyout card listing the sessions. Rendered with Direct2D via the TaskbarWidget submodule and published as a NativeAOT exe.

## Build Commands

```bash
# Build / run (JIT, fast iteration)
dotnet build -p:Platform=x64
dotnet run --project src/SessionsWidget/SessionsWidget.csproj -p:Platform=x64
dotnet test src/SessionsWidget.Tests/SessionsWidget.Tests.csproj -p:Platform=x64

# Publish the release exe: NativeAOT, single ~2 MB native file
# (needs the VS "Desktop development with C++" workload; vswhere.exe must be on PATH)
dotnet publish src/SessionsWidget/SessionsWidget.csproj -c Release -r win-x64 -p:Platform=x64 -o publish

# Build against a local taskbar-widget checkout instead of the submodule
dotnet build src/SessionsWidget/SessionsWidget.csproj -p:Platform=x64 -p:TaskbarWidgetDir=../taskbar-widget
```

## Architecture

- **SessionsWidget** (`src/SessionsWidget/`): the widget app, .NET 10 NativeAOT
- **TaskbarWidget** (`lib/taskbar-widget/`): git submodule. Direct2D-rendered taskbar widget toolkit with shared, deterministic cross-widget positioning

```
src/SessionsWidget/
├── Program.cs         # Entry point: SessionsApp.Start() + Widget.Run()
├── SessionsApp.cs     # Widget UI: three groups (icons + counts), flyout cards, menu, refresh scheduling
├── Sessions.cs        # SessionScanner (file I/O) + SessionLogic (pure parsing/classification, unit-tested)
├── CodexSessions.cs   # CodexScanner + CodexLogic: open Codex threads from ~/.codex rollouts
└── SessionsConfig.cs  # config.json: RefreshSeconds, ReadyMinutes, StartWithWindows
```

### Where the data comes from

- `~/.claude/sessions/<pid>.json`: Claude Code's registry of live sessions (`sessionId`, `cwd`, `name`, `status` busy/idle, `statusUpdatedAt`, `procStart`, `hostSessionId`). A file only counts if its process is alive and its start time matches `procStart` (pids get reused).
- `%APPDATA%\Claude\claude-code-sessions\**\<hostSessionId>.json`: the desktop app's metadata. `lastTurnEdgeAt > lastFocusedAt` means a finished turn you haven't seen (ready). `postTurnSummary.status_detail` is the one-line summary shown in the card; `needs_action` / `interruptedAwaitingPerson` also mean ready.
- `~/.claude/projects/<folder>/<sessionId>.jsonl`: transcript. Only the last 1 MB is read, and only for busy sessions, to find the tool call without a result.
- Terminal sessions have no desktop metadata: they count as ready for `ReadyMinutes` after going idle.
- Codex (`CodexSessions.cs`): no live registry, so "open" = written since the earliest running `codex` process started. Turns: `event_msg` `task_started` / `task_complete` / `turn_aborted`; tool calls: `response_item` `function_call` / `custom_tool_call` without a matching `*_output` (by `call_id`). Header (first line, `session_meta`) is read once per file to skip `thread_source` ≠ `user` (sub-agents). Names from `~/.codex/session_index.jsonl`. No "seen" signal: ready for `ReadyMinutes` after `task_complete`.
- The Codex group only appears while there are Codex threads; then both groups get a label (`SessionsApp.AddGroup`).
- Scans run on the thread pool every `RefreshSeconds` and post the result to the UI thread.

### Data Storage

- Config: `%LOCALAPPDATA%\SessionsWidget\config.json` (re-read before every scan)
- Logs: `%LOCALAPPDATA%\TaskbarWidget\logs\Claude.log` (set `TASKBARWIDGET_LOG=1` for verbose)

## Gotchas

- **Platform required**: Use `-p:Platform=x64` for all build commands.
- **Submodule**: Must initialize submodule before building.
- **NativeAOT**: no reflection-based JSON. Parse with `JsonDocument`/`JsonNode`.
- **Internal widget id**: `new Widget("Claude", …)` predates the SessionsWidget name (v1 was ClaudeWidget). Keep it: the taskbar order, monitor placement and log file are keyed by it.
- **Undocumented formats**: the session registry and desktop metadata are internal Claude Code / desktop app files and may change. Parsing is defensive; keep it that way.

## Releases

Version is derived from git tags. The GitHub Actions workflow automatically creates releases when a tag is pushed.

### How to Release

1. **Update CHANGELOG.md** with the new version section:
   ```markdown
   ## [v1.1.0] - YYYY-MM-DD

   ### Added
   - New feature description

   ### Changed
   - Changed behavior description

   ### Fixed
   - Bug fix description
   ```

2. **Commit the changelog**:
   ```bash
   git add CHANGELOG.md
   git commit -m "docs: update changelog for v1.1.0"
   git push
   ```

3. **Create and push the tag**:
   ```bash
   git tag v1.1.0
   git push origin v1.1.0
   ```

4. The workflow will automatically:
   - Build the exe and zip artifacts
   - Extract release notes from CHANGELOG.md for this version
   - Create a GitHub release with the artifacts and notes

### Changelog Format

Follow [Keep a Changelog](https://keepachangelog.com/) format:
- `### Added` - New features
- `### Changed` - Changes in existing functionality
- `### Deprecated` - Soon-to-be removed features
- `### Removed` - Removed features
- `### Fixed` - Bug fixes
- `### Security` - Security fixes

### Version Numbering

Follow [Semantic Versioning](https://semver.org/):
- **Major** (v2.0.0): Breaking changes
- **Minor** (v1.1.0): New features, backwards compatible
- **Patch** (v1.0.1): Bug fixes, backwards compatible

## CI/CD

### Workflows

- **CI** (`.github/workflows/ci.yml`): Runs on all pushes and PRs
  - Builds debug and release
  - Uploads portable exe artifact

- **Release** (`.github/workflows/release.yml`): Runs on version tags
  - Builds the NativeAOT exe and zip
  - Extracts changelog notes
  - Creates GitHub release with artifacts

## Commit Guidelines

Do not add `Co-Authored-By: Claude` or similar co-author lines to commits.
