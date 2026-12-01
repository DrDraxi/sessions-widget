# SessionsWidget

A Windows 11 taskbar widget that shows your local Claude Code sessions (and Codex threads) at a glance:

![SessionsWidget on the taskbar](docs/screenshot.png)

- **Working**: an animated spark and how many sessions are busy right now
- **Ready**: sessions that finished a turn you haven't looked at yet, or that need you (the check ripples for a few seconds when one finishes)
- **Idle**: everything else that's still open

While Codex has threads open, a second group appears next to it, and both get a small label ("Claude Code" / "Codex"). When Codex isn't running, the widget is a single row again.

![Claude Code and Codex groups side by side](docs/split-view.png)

Hover a group and a card expands with its sessions: the name, what each one is doing (the running tool, e.g. `Bash · Build the library`), what it finished, and for how long.

Built on [taskbar-widget](https://github.com/DrDraxi/taskbar-widget): Direct2D, drag to reorder, drag up to move it to another monitor's taskbar, and a single ~2 MB NativeAOT exe.

## Install

Download `SessionsWidget-<version>-win-x64.exe` from the releases and run it. It starts with Windows (untick it in the right-click menu).

## How it works

Every couple of seconds it reads:

1. `~/.claude/sessions/<pid>.json`: Claude Code's registry of live sessions (id, folder, name, busy/idle). Files whose process is gone are skipped.
2. For desktop-app sessions, the app's metadata in `%APPDATA%\Claude\claude-code-sessions`: when you last focused the session and when its last turn ended. A turn that ended after you last looked makes it **ready**; so does a pending action.
3. For busy sessions, the last 1 MB of the transcript (`~/.claude/projects/<folder>/<id>.jsonl`), to find the tool call that hasn't returned yet.

Terminal sessions have no desktop metadata, so they count as ready for `ReadyMinutes` after they finish.

Codex (CLI, `codex exec` or the desktop app) keeps no list of open threads, so while a Codex process is running, the widget reads the rollouts written since it started (`~/.codex/sessions/**/rollout-*.jsonl`, or `CODEX_HOME`). A turn that has started without a `task_complete` is working, and an open tool call is what it's doing. Thread names come from `session_index.jsonl`. Codex doesn't record which threads you've looked at, so a finished thread counts as ready for `ReadyMinutes`. Sub-agent threads are left out.

Nothing is sent anywhere; it only reads local files.

## Settings

Upgrading from ClaudeWidget (v1): the settings in `%LOCALAPPDATA%\ClaudeWidget` are copied over on first start.

`%LOCALAPPDATA%\SessionsWidget\config.json` (right-click → Edit settings…). All keys are optional:

| Key | Default | |
|---|---|---|
| `RefreshSeconds` | `2` | How often to look, 1–60 |
| `ReadyMinutes` | `10` | How long a terminal session counts as ready after it finishes |
| `ShowCodex` | `true` | Show open Codex threads as a second group |
| `StartWithWindows` | `true` | |

## Building

```bash
git submodule update --init --recursive
dotnet build -p:Platform=x64
dotnet test src/SessionsWidget.Tests/SessionsWidget.Tests.csproj -p:Platform=x64
dotnet publish src/SessionsWidget/SessionsWidget.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
```

Publishing needs the Visual Studio "Desktop development with C++" workload, with `vswhere.exe` on `PATH`.
