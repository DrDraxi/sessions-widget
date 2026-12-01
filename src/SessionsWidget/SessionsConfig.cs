using TaskbarWidget;

namespace SessionsWidget;

/// <summary><c>%LOCALAPPDATA%\SessionsWidget\config.json</c> (keys are case-insensitive; all optional).</summary>
public sealed class SessionsConfig
{
    readonly JsonConfig _json;

    public SessionsConfig(string? path = null) =>
        _json = new JsonConfig(path ?? Path.Combine(AppKit.DataDir("SessionsWidget", previousName: "ClaudeWidget"), "config.json"));

    public string FilePath => _json.Path;
    public void Reload() => _json.Reload();

    /// <summary>How often to look at the sessions, 1–60 s. Default 2.</summary>
    public int RefreshSeconds => Math.Clamp(_json.GetInt("RefreshSeconds", 2), 1, 60);

    /// <summary>
    /// Terminal sessions (which the desktop app doesn't track) count as ready for this many minutes
    /// after they finish, 1–1440. Default 10.
    /// </summary>
    public int ReadyMinutes => Math.Clamp(_json.GetInt("ReadyMinutes", 10), 1, 1440);

    public bool StartWithWindows => _json.GetBool("StartWithWindows", true);

    /// <summary>Also show open Codex threads (a second group appears while there are any). Default true.</summary>
    public bool ShowCodex => _json.GetBool("ShowCodex", true);

    public void SetStartWithWindows(bool enabled)
    {
        _json.Set("StartWithWindows", enabled);
        _json.Save();
    }

    /// <summary>Writes a config with the defaults if there isn't one yet (so "Edit settings…" has something to open).</summary>
    public void EnsureFile()
    {
        if (_json.Exists) return;
        _json.Set("RefreshSeconds", RefreshSeconds);
        _json.Set("ReadyMinutes", ReadyMinutes);
        _json.Set("ShowCodex", ShowCodex);
        _json.Set("StartWithWindows", StartWithWindows);
        _json.Save();
    }
}
