using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace SessionsWidget;

public enum SessionState { Working, Ready, Idle }

/// <summary>Which coding agent a session belongs to.</summary>
public enum SessionSource { Claude, Codex }

/// <summary>A live Claude Code session as the widget shows it.</summary>
/// <param name="Detail">What it's doing (working), what it finished (ready), or nothing (idle).</param>
/// <param name="Since">When it entered its current state (busy since, finished at, idle since).</param>
public sealed record Session(string Id, int Pid, string Name, SessionState State, string? Detail, DateTimeOffset Since, string? Folder,
    SessionSource Source = SessionSource.Claude);

/// <summary>
/// One <c>~/.claude/sessions/&lt;pid&gt;.json</c>: Claude Code's own registry of live processes,
/// with the session id, folder, name and busy/idle status.
/// </summary>
internal sealed record Registry(int Pid, string SessionId, string? Cwd, string? Name, string Status,
    long StatusUpdatedAt, long ProcStart, string? HostSessionId)
{
    public static Registry? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            int pid = Json.Int(r, "pid") ?? 0;
            var sid = Json.Str(r, "sessionId");
            if (pid <= 0 || sid == null) return null;
            long.TryParse(Json.Str(r, "procStart"), out long procStart);
            return new Registry(pid, sid, Json.Str(r, "cwd"), Json.Str(r, "name"), Json.Str(r, "status") ?? "idle",
                Json.Long(r, "statusUpdatedAt") ?? Json.Long(r, "updatedAt") ?? 0, procStart, Json.Str(r, "hostSessionId"));
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// The desktop app's metadata for a session (<c>%APPDATA%\Claude\claude-code-sessions\…\local_*.json</c>):
/// when you last looked at it and when its last turn ended, which is what tells "ready" from "idle".
/// </summary>
internal sealed record DesktopMeta(string? Title, long LastFocusedAt, long LastTurnEdgeAt, string? Summary, bool NeedsYou)
{
    public static DesktopMeta? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string? summary = null, needsAction = null;
            if (r.TryGetProperty("postTurnSummary", out var pts) && pts.ValueKind == JsonValueKind.Object)
            {
                summary = Json.Str(pts, "status_detail");
                needsAction = Json.Str(pts, "needs_action");
            }
            bool awaiting = r.TryGetProperty("interruptedAwaitingPerson", out var iap)
                && iap.ValueKind is not (JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined);
            return new DesktopMeta(Json.Str(r, "title"), Json.Long(r, "lastFocusedAt") ?? 0, Json.Long(r, "lastTurnEdgeAt") ?? 0,
                summary, awaiting || !string.IsNullOrWhiteSpace(needsAction));
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>A tool call in the transcript that hasn't returned yet.</summary>
internal readonly record struct PendingTool(string Name, string? Summary, DateTimeOffset? Started);

internal static class Json
{
    public static string? Str(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    public static long? Long(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : null;

    public static int? Int(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : null;
}

/// <summary>Reading and classifying sessions. Pure functions; <see cref="SessionScanner"/> does the I/O.</summary>
internal static class SessionLogic
{
    /// <summary>
    /// Working: the session is busy. Ready: it finished a turn you haven't looked at yet, or it needs you.
    /// Idle: everything else. Terminal sessions (no desktop metadata) count as ready for
    /// <paramref name="readyWindow"/> after they go idle.
    /// </summary>
    public static SessionState Classify(Registry r, DesktopMeta? meta, DateTimeOffset now, TimeSpan readyWindow)
    {
        if (r.Status.Equals("busy", StringComparison.OrdinalIgnoreCase)) return SessionState.Working;
        if (!r.Status.Equals("idle", StringComparison.OrdinalIgnoreCase)) return SessionState.Ready; // waiting on you
        if (meta != null)
        {
            if (meta.NeedsYou) return SessionState.Ready;
            return meta.LastTurnEdgeAt > meta.LastFocusedAt ? SessionState.Ready : SessionState.Idle;
        }
        var idleSince = DateTimeOffset.FromUnixTimeMilliseconds(r.StatusUpdatedAt);
        return r.StatusUpdatedAt > 0 && now - idleSince < readyWindow ? SessionState.Ready : SessionState.Idle;
    }

    /// <summary>The most recent tool call without a result, from the end of a transcript (JSONL lines).</summary>
    public static PendingTool? FindPendingTool(IEnumerable<string> lines)
    {
        var pending = new Dictionary<string, PendingTool>();
        var order = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length < 2 || line[0] != '{' || line.Length > 2_000_000) continue;
            bool use = line.Contains("\"tool_use\""), result = line.Contains("\"tool_result\"");
            if (!use && !result) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var e = doc.RootElement;
                if (e.TryGetProperty("isSidechain", out var sc) && sc.ValueKind == JsonValueKind.True) continue;
                if (!e.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) continue;
                if (!msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) continue;
                DateTimeOffset? at = Json.Str(e, "timestamp") is { } ts && DateTimeOffset.TryParse(ts, out var t) ? t : null;
                foreach (var c in content.EnumerateArray())
                {
                    var type = Json.Str(c, "type");
                    if (type == "tool_use" && Json.Str(c, "id") is { } id)
                    {
                        var input = c.TryGetProperty("input", out var inp) ? inp : default;
                        pending[id] = new PendingTool(Json.Str(c, "name") ?? "tool", Summarize(input), at);
                        order.Add(id);
                    }
                    else if (type == "tool_result" && Json.Str(c, "tool_use_id") is { } rid)
                        pending.Remove(rid);
                }
            }
            catch (JsonException) { }
        }
        for (int i = order.Count - 1; i >= 0; i--)
            if (pending.TryGetValue(order[i], out var p)) return p;
        return null;
    }

    static string? Summarize(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return null;
        foreach (var k in new[] { "description", "command", "file_path", "path", "pattern", "url", "query", "skill", "prompt" })
            if (Json.Str(input, k) is { } v) return OneLine(v);
        return null;
    }

    public static string OneLine(string s)
    {
        var sb = new StringBuilder(Math.Min(s.Length, 200));
        bool space = false;
        foreach (char ch in s)
        {
            if (char.IsWhiteSpace(ch)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
            if (sb.Length >= 200) break;
        }
        return sb.ToString();
    }

    /// <summary>"12s", "4m", "2h 5m", "3d".</summary>
    public static string Ago(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalSeconds < 60) return $"{(int)t.TotalSeconds}s";
        if (t.TotalMinutes < 60) return $"{(int)t.TotalMinutes}m";
        if (t.TotalHours < 24) return t.Minutes == 0 ? $"{(int)t.TotalHours}h" : $"{(int)t.TotalHours}h {t.Minutes}m";
        return $"{(int)t.TotalDays}d";
    }

    /// <summary>Last folder name of a path ("C:\a\widgets" → "widgets").</summary>
    public static string? FolderName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var trimmed = path.TrimEnd('\\', '/');
        int i = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        return i >= 0 ? trimmed[(i + 1)..] : trimmed;
    }
}

/// <summary>
/// Finds the live Claude Code sessions on this PC: the registry files in <c>~/.claude/sessions</c> whose
/// process is still running, plus the desktop app's metadata and, for busy sessions, the tool call
/// they're waiting on (from the end of the transcript).
/// </summary>
public sealed class SessionScanner
{
    const int TailBytes = 1 << 20;

    readonly string _sessionsDir, _projectsDir, _desktopDir;
    readonly Dictionary<string, string> _metaPaths = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string?> _transcripts = new(StringComparer.OrdinalIgnoreCase);
    long _metaIndexedAt; // TickCount64 of the last index (0 = never)

    public SessionScanner(string? claudeDir = null, string? desktopDir = null)
    {
        claudeDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        desktopDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code-sessions");
        _sessionsDir = Path.Combine(claudeDir, "sessions");
        _projectsDir = Path.Combine(claudeDir, "projects");
        _desktopDir = desktopDir;
    }

    public TimeSpan ReadyWindow { get; set; } = TimeSpan.FromMinutes(10);

    public List<Session> Scan(DateTimeOffset now)
    {
        var list = new List<Session>();
        if (!Directory.Exists(_sessionsDir)) return list;

        foreach (var file in Directory.EnumerateFiles(_sessionsDir, "*.json"))
        {
            Registry? r;
            try { r = Registry.Parse(File.ReadAllText(file)); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
            if (r == null || !IsAlive(r)) continue;

            var meta = r.HostSessionId != null ? ReadMeta(r.HostSessionId) : null;
            var state = SessionLogic.Classify(r, meta, now, ReadyWindow);
            string name = r.Name ?? meta?.Title ?? SessionLogic.FolderName(r.Cwd) ?? "Untitled session";
            var statusAt = r.StatusUpdatedAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(r.StatusUpdatedAt) : now;

            string? detail = null;
            var since = statusAt;
            switch (state)
            {
                case SessionState.Working:
                    var tool = PendingTool(r.SessionId);
                    detail = tool is { } t ? (t.Summary != null ? $"{t.Name} · {t.Summary}" : t.Name) : "Thinking";
                    break;
                case SessionState.Ready:
                    detail = meta?.Summary;
                    if (meta is { LastTurnEdgeAt: > 0 }) since = DateTimeOffset.FromUnixTimeMilliseconds(meta.LastTurnEdgeAt);
                    break;
            }
            list.Add(new Session(r.SessionId, r.Pid, name, state, detail, since, r.Cwd));
        }
        return list.OrderByDescending(s => s.Since).ToList();
    }

    /// <summary>The process is running and is the one that wrote the file (pids get reused).</summary>
    static bool IsAlive(Registry r)
    {
        try
        {
            using var p = Process.GetProcessById(r.Pid);
            if (r.ProcStart == 0) return true;
            try { return Math.Abs(p.StartTime.ToUniversalTime().ToFileTimeUtc() - r.ProcStart) < 20_000_000; } // 2 s
            catch { return true; } // no access to its start time: trust the pid
        }
        catch { return false; }
    }

    DesktopMeta? ReadMeta(string hostSessionId)
    {
        if (!_metaPaths.ContainsKey(hostSessionId) && (_metaIndexedAt == 0 || Environment.TickCount64 - _metaIndexedAt > 10_000)) IndexMeta();
        if (!_metaPaths.TryGetValue(hostSessionId, out var path)) return null;
        try { return DesktopMeta.Parse(File.ReadAllText(path)); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    void IndexMeta()
    {
        _metaIndexedAt = Environment.TickCount64;
        if (!Directory.Exists(_desktopDir)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(_desktopDir, "local_*.json", SearchOption.AllDirectories))
                _metaPaths[Path.GetFileNameWithoutExtension(f)] = f;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    PendingTool? PendingTool(string sessionId)
    {
        if (!_transcripts.TryGetValue(sessionId, out var path) || path == null)
        {
            path = null;
            try
            {
                if (Directory.Exists(_projectsDir))
                    path = Directory.EnumerateFiles(_projectsDir, sessionId + ".jsonl", SearchOption.AllDirectories).FirstOrDefault();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _transcripts[sessionId] = path;
        }
        if (path == null) return null;
        try { return SessionLogic.FindPendingTool(Tail(path, TailBytes)); }
        catch (IOException) { return null; }
    }

    /// <summary>The last <paramref name="bytes"/> of a file as lines (transcripts can be 60+ MB).</summary>
    static IEnumerable<string> Tail(string path, int bytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long start = Math.Max(0, fs.Length - bytes);
        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[fs.Length - start];
        int read = 0, n;
        while (read < buf.Length && (n = fs.Read(buf, read, buf.Length - read)) > 0) read += n;
        var lines = Encoding.UTF8.GetString(buf, 0, read).Split('\n');
        return start > 0 ? lines.Skip(1) : lines; // the first line is cut off
    }
}
