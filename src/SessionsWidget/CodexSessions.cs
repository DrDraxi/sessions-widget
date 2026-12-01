using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SessionsWidget;

/// <summary>Where a Codex rollout's last turn stands, read from the end of the file.</summary>
internal sealed record CodexTurn(bool Running, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, bool Aborted,
    string? LastMessage, PendingTool? Tool, string? Cwd);

/// <summary>
/// Reading Codex rollouts (<c>~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl</c>). Pure functions;
/// <see cref="CodexScanner"/> does the I/O.
/// </summary>
internal static partial class CodexLogic
{
    /// <summary>
    /// Replays the turn events: <c>task_started</c> opens a turn, <c>task_complete</c> / <c>turn_aborted</c> close it,
    /// and tool calls without an output are what a running turn is doing.
    /// </summary>
    public static CodexTurn ParseTail(IEnumerable<string> lines)
    {
        bool running = false, aborted = false, sawTurn = false;
        DateTimeOffset? started = null, ended = null;
        string? last = null, cwd = null;
        var pending = new Dictionary<string, PendingTool>();
        var order = new List<string>();

        foreach (var line in lines)
        {
            if (line.Length < 2 || line[0] != '{' || line.Length > 2_000_000) continue;
            if (!line.Contains("task_started") && !line.Contains("task_complete") && !line.Contains("turn_aborted")
                && !line.Contains("_call") && !line.Contains("turn_context")) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var e = doc.RootElement;
                if (!e.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object) continue;
                DateTimeOffset? at = Json.Str(e, "timestamp") is { } ts && DateTimeOffset.TryParse(ts, out var t) ? t : null;
                string? kind = Json.Str(e, "type"), sub = Json.Str(p, "type");

                if (kind == "turn_context") { cwd = Json.Str(p, "cwd") ?? cwd; continue; }
                switch (sub)
                {
                    case "task_started":
                        sawTurn = true;
                        running = true; aborted = false; started = at; ended = null;
                        pending.Clear(); order.Clear();
                        break;
                    case "task_complete":
                        sawTurn = true;
                        running = false; ended = at; last = Json.Str(p, "last_agent_message") ?? last;
                        break;
                    case "turn_aborted":
                        sawTurn = true;
                        running = false; aborted = true; ended = at;
                        break;
                    case "function_call" or "custom_tool_call" when Json.Str(p, "call_id") is { } id:
                        string name = Json.Str(p, "name") ?? "tool";
                        string? input = Json.Str(p, "arguments") ?? Json.Str(p, "input");
                        pending[id] = new PendingTool(ToolLabel(name), Summarize(name, input), at);
                        order.Add(id);
                        break;
                    case "function_call_output" or "custom_tool_call_output" when Json.Str(p, "call_id") is { } oid:
                        pending.Remove(oid);
                        break;
                }
            }
            catch (JsonException) { }
        }

        // A long turn can start before the part of the file we read: open tool calls mean it's still going.
        if (!sawTurn && pending.Count > 0) running = true;

        PendingTool? tool = null;
        if (running)
            for (int i = order.Count - 1; i >= 0 && tool == null; i--)
                if (pending.TryGetValue(order[i], out var pt)) tool = pt;
        return new CodexTurn(running, started, ended, aborted, FirstLine(last), tool, cwd);
    }

    /// <summary>True for threads a person started (not sub-agents or reviewers), from the rollout's first line.</summary>
    public static bool IsUserThread(string firstLine, out string? cwd)
    {
        cwd = null;
        try
        {
            using var doc = JsonDocument.Parse(firstLine);
            var e = doc.RootElement;
            if (Json.Str(e, "type") != "session_meta" || !e.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object)
                return true; // unknown header: show it rather than hide it
            cwd = Json.Str(p, "cwd");
            if (Json.Str(p, "thread_source") is { } ts && ts != "user") return false;
            return !(p.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Object && src.TryGetProperty("subagent", out _));
        }
        catch (JsonException) { return true; }
    }

    /// <summary>Thread names from <c>session_index.jsonl</c> (later lines win).</summary>
    public static Dictionary<string, string> ParseIndex(IEnumerable<string> lines)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            if (line.Length < 2 || line[0] != '{') continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (Json.Str(doc.RootElement, "id") is { } id && Json.Str(doc.RootElement, "thread_name") is { } n) names[id] = SessionLogic.OneLine(n);
            }
            catch (JsonException) { }
        }
        return names;
    }

    /// <summary>The thread id at the end of <c>rollout-2026-09-17T20-03-31-&lt;uuid&gt;.jsonl</c>.</summary>
    public static string ThreadId(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Length >= 36 ? name[^36..] : name;
    }

    static string ToolLabel(string name) => name switch
    {
        "shell_command" or "shell" or "exec_command" or "exec" or "local_shell" => "Shell",
        "apply_patch" => "Edit",
        "spawn_agent" => "Agent",
        _ => name,
    };

    static string? Summarize(string name, string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (name == "apply_patch")
            return PatchFile().Match(input) is { Success: true } m ? m.Groups[1].Value.Trim() : null;

        // JSON arguments ({"command": "..."} / {"cmd": ["pwsh", "-c", "..."]} / {"task_name": ...}).
        if (input.TrimStart().StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(input);
                var a = doc.RootElement;
                foreach (var k in new[] { "command", "cmd", "description", "task_name", "path", "query", "uri", "url" })
                {
                    if (!a.TryGetProperty(k, out var v)) continue;
                    if (v.ValueKind == JsonValueKind.String) return SessionLogic.OneLine(v.GetString()!);
                    if (v.ValueKind == JsonValueKind.Array)
                        return SessionLogic.OneLine(string.Join(' ', v.EnumerateArray().Select(x => x.ToString()).TakeLast(1)));
                }
            }
            catch (JsonException) { }
            return null;
        }

        // Code-mode tool calls: tools.shell_command({"command":"..."}) inside a script.
        return CommandInScript().Match(input) is { Success: true } c
            ? SessionLogic.OneLine(Regex.Unescape(c.Groups[1].Value)) : null;
    }

    static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('#', '-', '*', ' ').Replace("**", "").Replace("`", "");
            if (line.Length > 0) return SessionLogic.OneLine(line);
        }
        return null;
    }

    [GeneratedRegex(@"\*\*\* (?:Update|Add|Delete) File: ([^\r\n]+)")]
    private static partial Regex PatchFile();

    [GeneratedRegex(@"[""']?(?:command|cmd)[""']?\s*:\s*""((?:[^""\\]|\\.)*)""")]
    private static partial Regex CommandInScript();
}

/// <summary>
/// Finds open Codex threads: while a Codex process runs (CLI, <c>codex exec</c> or the desktop app), the rollouts
/// written since it started. Codex keeps no record of which threads you've looked at, so a finished thread counts
/// as ready for <see cref="ReadyWindow"/>, like Claude terminal sessions.
/// </summary>
public sealed class CodexScanner
{
    const int TailBytes = 512 * 1024;

    readonly string _sessionsDir, _indexPath;
    readonly Func<IReadOnlyList<DateTime>> _processStarts;
    List<string> _rollouts = new();
    long _listedAt;
    readonly Dictionary<string, (bool User, string? Cwd)> _headers = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    DateTime _indexWritten;

    /// <param name="processStarts">UTC start times of running Codex processes (tests pass their own).</param>
    public CodexScanner(string? codexDir = null, Func<IReadOnlyList<DateTime>>? processStarts = null)
    {
        codexDir ??= Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home
            ? home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        _sessionsDir = Path.Combine(codexDir, "sessions");
        _indexPath = Path.Combine(codexDir, "session_index.jsonl");
        _processStarts = processStarts ?? CodexProcessStarts;
    }

    public TimeSpan ReadyWindow { get; set; } = TimeSpan.FromMinutes(10);

    public List<Session> Scan(DateTimeOffset now)
    {
        var list = new List<Session>();
        var starts = _processStarts();
        if (starts.Count == 0 || !Directory.Exists(_sessionsDir)) return list;
        var since = starts.Min().AddSeconds(-5);

        if (_listedAt == 0 || Environment.TickCount64 - _listedAt > 15_000) ListRollouts();
        LoadIndex();

        foreach (var path in _rollouts)
        {
            DateTime written;
            try { written = File.GetLastWriteTimeUtc(path); } catch (IOException) { continue; }
            if (written < since) continue;

            var (user, headerCwd) = Header(path);
            if (!user) continue;

            CodexTurn turn;
            try { turn = CodexLogic.ParseTail(Tail(path, TailBytes)); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            string id = CodexLogic.ThreadId(path);
            string? cwd = turn.Cwd ?? headerCwd;
            string name = _names.TryGetValue(id, out var n) ? n : SessionLogic.FolderName(cwd) ?? "Codex thread";
            var writtenAt = new DateTimeOffset(written, TimeSpan.Zero);

            Session s;
            if (turn.Running)
            {
                string detail = turn.Tool is { } t ? (t.Summary != null ? $"{t.Name} · {t.Summary}" : t.Name) : "Thinking";
                s = new Session(id, 0, name, SessionState.Working, detail, turn.StartedAt ?? writtenAt, cwd, SessionSource.Codex);
            }
            else
            {
                var ended = turn.EndedAt ?? writtenAt;
                bool ready = !turn.Aborted && turn.EndedAt != null && now - ended < ReadyWindow;
                s = new Session(id, 0, name, ready ? SessionState.Ready : SessionState.Idle, ready ? turn.LastMessage : null,
                    ended, cwd, SessionSource.Codex);
            }
            list.Add(s);
        }
        return list.OrderByDescending(s => s.Since).ToList();
    }

    static IReadOnlyList<DateTime> CodexProcessStarts()
    {
        var starts = new List<DateTime>();
        foreach (var p in Process.GetProcessesByName("codex"))
        {
            try { starts.Add(p.StartTime.ToUniversalTime()); }
            catch { starts.Add(DateTime.UtcNow.AddDays(-1)); } // no access: assume it's been up a while
            finally { p.Dispose(); }
        }
        return starts;
    }

    void ListRollouts()
    {
        _listedAt = Environment.TickCount64;
        try { _rollouts = Directory.EnumerateFiles(_sessionsDir, "rollout-*.jsonl", SearchOption.AllDirectories).ToList(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void LoadIndex()
    {
        try
        {
            if (!File.Exists(_indexPath)) return;
            var written = File.GetLastWriteTimeUtc(_indexPath);
            if (written == _indexWritten) return;
            using var fs = new FileStream(_indexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs, Encoding.UTF8);
            _names = CodexLogic.ParseIndex(r.ReadToEnd().Split('\n'));
            _indexWritten = written;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    (bool User, string? Cwd) Header(string path)
    {
        if (_headers.TryGetValue(path, out var h)) return h;
        h = (true, null);
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[(int)Math.Min(fs.Length, 256 * 1024)];
            int read = 0, n;
            while (read < buf.Length && (n = fs.Read(buf, read, buf.Length - read)) > 0) read += n;
            int nl = Array.IndexOf(buf, (byte)'\n', 0, read);
            if (nl < 0) return h; // header not written yet: look again next time
            bool user = CodexLogic.IsUserThread(Encoding.UTF8.GetString(buf, 0, nl), out var cwd);
            h = (user, cwd);
            _headers[path] = h;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return h;
    }

    static IEnumerable<string> Tail(string path, int bytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long start = Math.Max(0, fs.Length - bytes);
        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[fs.Length - start];
        int read = 0, n;
        while (read < buf.Length && (n = fs.Read(buf, read, buf.Length - read)) > 0) read += n;
        var lines = Encoding.UTF8.GetString(buf, 0, read).Split('\n');
        return start > 0 ? lines.Skip(1) : lines;
    }
}
