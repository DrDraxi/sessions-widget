# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [v2.1.0] - 2026-12-01

### Added
- Codex threads: while Codex (CLI, `codex exec` or the desktop app) runs, its open threads show up as a second group, working / ready / idle, with their own hover cards (running shell command or edited file, or the first line of the answer)
- Both groups get a small "Claude Code" / "Codex" label while Codex threads are shown; otherwise the widget is a single row as before
- `ShowCodex` setting (default `true`)

## [v2.0.0] - 2026-12-01

### Changed
- Renamed to **SessionsWidget** (was ClaudeWidget), together with the repo (`DrDraxi/sessions-widget`) and the exe (`SessionsWidget-<version>-win-x64.exe`)
- Settings now live in `%LOCALAPPDATA%\SessionsWidget`; on first start they're copied from `%LOCALAPPDATA%\ClaudeWidget`
- The old "ClaudeWidget" startup entry is removed; the widget registers itself as "SessionsWidget". It keeps its place on the taskbar and its monitor

## [v1.0.0] - 2026-12-01

### Added
- Taskbar widget showing how many local Claude Code sessions are working, ready for you, and idle
- Animated spark while sessions are working; the ready check ripples when a session finishes
- Hover a group to expand a card listing its sessions: name, the running tool or what it finished, and for how long
- Settings: `RefreshSeconds`, `ReadyMinutes` (terminal sessions), `StartWithWindows`
