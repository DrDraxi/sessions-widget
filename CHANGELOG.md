# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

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
