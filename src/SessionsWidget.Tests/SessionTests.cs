using SessionsWidget;

namespace SessionsWidget.Tests;

public class SessionTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(1_796_150_000_000);
    static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    static Registry Reg(string status, long statusAt = 0, string? host = null) =>
        new(1234, "sid", @"C:\work\proj", "Name", status, statusAt, 0, host);

    [Fact]
    public void Registry_parses_the_session_file()
    {
        var r = Registry.Parse("""
            {"pid":31944,"sessionId":"2d3a6d3a-b685-4593-b6ef-9bdf3db0898a","cwd":"C:\\Users\\me\\Widgets",
             "procStart":"134401704388393532","name":"Lightweight UI rewrite","status":"busy",
             "updatedAt":1795710393000,"statusUpdatedAt":1795710393572,"hostSessionId":"local_c7199387"}
            """);
        Assert.NotNull(r);
        Assert.Equal(31944, r!.Pid);
        Assert.Equal("2d3a6d3a-b685-4593-b6ef-9bdf3db0898a", r.SessionId);
        Assert.Equal("busy", r.Status);
        Assert.Equal(1795710393572, r.StatusUpdatedAt);
        Assert.Equal(134401704388393532, r.ProcStart);
        Assert.Equal("local_c7199387", r.HostSessionId);
        Assert.Equal("Lightweight UI rewrite", r.Name);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"pid":5}""")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Registry_rejects_incomplete_files(string json) => Assert.Null(Registry.Parse(json));

    [Fact]
    public void DesktopMeta_reads_focus_turn_and_summary()
    {
        var m = DesktopMeta.Parse("""
            {"title":"Process checker","lastFocusedAt":100,"lastTurnEdgeAt":200,
             "postTurnSummary":{"status_category":"completed","status_detail":"explained the script","needs_action":""},
             "interruptedAwaitingPerson":null}
            """);
        Assert.NotNull(m);
        Assert.Equal(100, m!.LastFocusedAt);
        Assert.Equal(200, m.LastTurnEdgeAt);
        Assert.Equal("explained the script", m.Summary);
        Assert.False(m.NeedsYou);
    }

    [Fact]
    public void DesktopMeta_needs_action_means_it_needs_you()
    {
        var m = DesktopMeta.Parse("""{"postTurnSummary":{"needs_action":"approve the deploy"}}""");
        Assert.True(m!.NeedsYou);
    }

    [Fact]
    public void Busy_is_working() =>
        Assert.Equal(SessionState.Working, SessionLogic.Classify(Reg("busy"), null, Now, Window));

    [Fact]
    public void Unknown_non_idle_status_is_ready() =>
        Assert.Equal(SessionState.Ready, SessionLogic.Classify(Reg("waiting"), null, Now, Window));

    [Fact]
    public void Finished_after_you_last_looked_is_ready()
    {
        var meta = new DesktopMeta("t", LastFocusedAt: 100, LastTurnEdgeAt: 200, null, false);
        Assert.Equal(SessionState.Ready, SessionLogic.Classify(Reg("idle", host: "local_x"), meta, Now, Window));
    }

    [Fact]
    public void Seen_since_it_finished_is_idle()
    {
        var meta = new DesktopMeta("t", LastFocusedAt: 300, LastTurnEdgeAt: 200, null, false);
        Assert.Equal(SessionState.Idle, SessionLogic.Classify(Reg("idle", host: "local_x"), meta, Now, Window));
    }

    [Fact]
    public void Seen_but_needs_you_is_ready()
    {
        var meta = new DesktopMeta("t", LastFocusedAt: 300, LastTurnEdgeAt: 200, null, NeedsYou: true);
        Assert.Equal(SessionState.Ready, SessionLogic.Classify(Reg("idle", host: "local_x"), meta, Now, Window));
    }

    [Fact]
    public void Terminal_session_is_ready_for_a_while_after_it_goes_idle()
    {
        long recent = Now.AddMinutes(-3).ToUnixTimeMilliseconds(), old = Now.AddMinutes(-30).ToUnixTimeMilliseconds();
        Assert.Equal(SessionState.Ready, SessionLogic.Classify(Reg("idle", recent), null, Now, Window));
        Assert.Equal(SessionState.Idle, SessionLogic.Classify(Reg("idle", old), null, Now, Window));
    }

    [Fact]
    public void Pending_tool_is_the_last_call_without_a_result()
    {
        var lines = new[]
        {
            """{"type":"assistant","timestamp":"2026-12-01T10:00:00Z","message":{"content":[{"type":"tool_use","id":"a","name":"Read","input":{"file_path":"C:\\x.cs"}}]}}""",
            """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"a","content":"ok"}]}}""",
            """{"type":"assistant","timestamp":"2026-12-01T10:01:00Z","message":{"content":[{"type":"tool_use","id":"b","name":"Bash","input":{"command":"dotnet  build\n -c Release","description":"Build the library"}}]}}""",
        };
        var p = SessionLogic.FindPendingTool(lines);
        Assert.NotNull(p);
        Assert.Equal("Bash", p!.Value.Name);
        Assert.Equal("Build the library", p.Value.Summary);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T10:01:00Z"), p.Value.Started);
    }

    [Fact]
    public void No_pending_tool_when_every_call_returned()
    {
        var lines = new[]
        {
            """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"a","name":"Read","input":{}}]}}""",
            """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"a"}]}}""",
            "garbage line with \"tool_use\" in it",
            "",
        };
        Assert.Null(SessionLogic.FindPendingTool(lines));
    }

    [Fact]
    public void Sidechain_calls_are_ignored()
    {
        var lines = new[]
        {
            """{"type":"assistant","isSidechain":true,"message":{"content":[{"type":"tool_use","id":"a","name":"Grep","input":{}}]}}""",
        };
        Assert.Null(SessionLogic.FindPendingTool(lines));
    }

    [Theory]
    [InlineData(5, "5s")]
    [InlineData(65, "1m")]
    [InlineData(3600, "1h")]
    [InlineData(3900, "1h 5m")]
    [InlineData(90000, "1d")]
    [InlineData(-4, "0s")]
    public void Ago_formats_short_spans(int seconds, string expected) =>
        Assert.Equal(expected, SessionLogic.Ago(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(@"C:\Users\me\Widgets", "Widgets")]
    [InlineData(@"C:\Users\me\Widgets\", "Widgets")]
    [InlineData("/home/me/proj", "proj")]
    [InlineData(null, null)]
    public void FolderName_is_the_last_segment(string? path, string? expected) =>
        Assert.Equal(expected, SessionLogic.FolderName(path));

    [Fact]
    public void OneLine_collapses_whitespace() =>
        Assert.Equal("a b c", SessionLogic.OneLine("  a\n\n b\t c  "));

    [Fact]
    public void Scanner_reads_live_sessions_from_a_folder()
    {
        var root = Directory.CreateTempSubdirectory("sessionswidget-test").FullName;
        try
        {
            var sessions = Directory.CreateDirectory(Path.Combine(root, ".claude", "sessions")).FullName;
            var desktop = Directory.CreateDirectory(Path.Combine(root, "desktop", "a", "b")).FullName;
            int pid = Environment.ProcessId; // a process that's certainly alive
            File.WriteAllText(Path.Combine(sessions, $"{pid}.json"),
                $$"""{"pid":{{pid}},"sessionId":"s1","cwd":"C:\\proj","name":"Live one","status":"idle","statusUpdatedAt":1000,"hostSessionId":"local_1"}""");
            File.WriteAllText(Path.Combine(sessions, "999999.json"),
                """{"pid":999999,"sessionId":"s2","status":"busy"}"""); // dead process
            File.WriteAllText(Path.Combine(sessions, "1.abc.key"), "{}");
            File.WriteAllText(Path.Combine(desktop, "local_1.json"),
                """{"lastFocusedAt":10,"lastTurnEdgeAt":20,"postTurnSummary":{"status_detail":"fixed the bug"}}""");

            var list = new SessionScanner(Path.Combine(root, ".claude"), Path.Combine(root, "desktop")).Scan(Now);

            var s = Assert.Single(list);
            Assert.Equal("Live one", s.Name);
            Assert.Equal(SessionState.Ready, s.State);
            Assert.Equal("fixed the bug", s.Detail);
            Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(20), s.Since);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
