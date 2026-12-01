using SessionsWidget;

namespace SessionsWidget.Tests;

/// <summary>Lines are shaped like real Codex 0.153 rollouts (trimmed).</summary>
public class CodexTests
{
    const string Meta = """{"timestamp":"2026-09-17T18:03:32.344Z","type":"session_meta","payload":{"id":"01a0b089-bcc6-77b3-a976-7decc8eb5eb1","cwd":"C:\\Users\\me\\proj","originator":"codex-tui","source":"cli","thread_source":"user"}}""";
    const string Context = """{"timestamp":"2026-09-17T18:03:33Z","type":"turn_context","payload":{"turn_id":"t1","cwd":"C:\\Users\\me\\proj"}}""";
    const string Started = """{"timestamp":"2026-09-17T18:03:33.000Z","type":"event_msg","payload":{"type":"task_started","turn_id":"t1","started_at":1789000000}}""";
    const string ShellCall = """{"timestamp":"2026-09-17T18:03:35.000Z","type":"response_item","payload":{"type":"function_call","name":"shell_command","arguments":"{\"command\": \"dotnet test -c Release\", \"workdir\": \"C:\\\\x\"}","call_id":"call_1"}}""";
    const string ShellOut = """{"timestamp":"2026-09-17T18:03:39.000Z","type":"response_item","payload":{"type":"function_call_output","call_id":"call_1","output":"ok"}}""";
    const string Complete = """{"timestamp":"2026-09-17T18:03:40.463Z","type":"event_msg","payload":{"type":"task_complete","turn_id":"t1","last_agent_message":"## Done\n**Fixed** the `build` and added tests."}}""";
    const string Aborted = """{"timestamp":"2026-09-17T18:03:41Z","type":"event_msg","payload":{"type":"turn_aborted","turn_id":"t1","reason":"interrupted"}}""";

    [Fact]
    public void Running_turn_reports_the_open_tool_call()
    {
        var t = CodexLogic.ParseTail(new[] { Meta, Context, Started, ShellCall });
        Assert.True(t.Running);
        Assert.Equal("Shell", t.Tool!.Value.Name);
        Assert.Equal("dotnet test -c Release", t.Tool.Value.Summary);
        Assert.Equal(DateTimeOffset.Parse("2026-09-17T18:03:33Z"), t.StartedAt);
        Assert.Equal(@"C:\Users\me\proj", t.Cwd);
    }

    [Fact]
    public void Running_turn_without_open_calls_is_thinking()
    {
        var t = CodexLogic.ParseTail(new[] { Started, ShellCall, ShellOut });
        Assert.True(t.Running);
        Assert.Null(t.Tool);
    }

    [Fact]
    public void Completed_turn_keeps_the_first_line_of_the_answer()
    {
        var t = CodexLogic.ParseTail(new[] { Started, ShellCall, ShellOut, Complete });
        Assert.False(t.Running);
        Assert.False(t.Aborted);
        Assert.Equal("Done", t.LastMessage);
        Assert.Equal(DateTimeOffset.Parse("2026-09-17T18:03:40.463Z"), t.EndedAt);
    }

    [Fact]
    public void Aborted_turn_is_not_running()
    {
        var t = CodexLogic.ParseTail(new[] { Started, ShellCall, Aborted });
        Assert.False(t.Running);
        Assert.True(t.Aborted);
    }

    [Fact]
    public void Turn_that_started_before_the_tail_still_counts_as_running()
    {
        var t = CodexLogic.ParseTail(new[] { ShellCall });
        Assert.True(t.Running);
    }

    [Fact]
    public void Code_mode_exec_shows_the_command_inside_the_script()
    {
        const string exec = """{"timestamp":"2026-09-17T18:03:35Z","type":"response_item","payload":{"type":"custom_tool_call","name":"exec","call_id":"c2","input":"const r = await tools.shell_command({\"command\":\"rg --files -g \\\"*.md\\\"\",\"workdir\":\"C:\\\\x\"});"}}""";
        var t = CodexLogic.ParseTail(new[] { Started, exec });
        Assert.Equal("Shell", t.Tool!.Value.Name);
        Assert.Equal("rg --files -g \"*.md\"", t.Tool.Value.Summary);
    }

    [Fact]
    public void Apply_patch_shows_the_file()
    {
        const string patch = """{"timestamp":"2026-09-17T18:03:35Z","type":"response_item","payload":{"type":"custom_tool_call","name":"apply_patch","call_id":"c3","input":"*** Begin Patch\n*** Update File: Assets/Scripts/Spawner.cs\n@@\n-old\n+new"}}""";
        var t = CodexLogic.ParseTail(new[] { Started, patch });
        Assert.Equal("Edit", t.Tool!.Value.Name);
        Assert.Equal("Assets/Scripts/Spawner.cs", t.Tool.Value.Summary);
    }

    [Theory]
    [InlineData(Meta, true)]
    [InlineData("""{"type":"session_meta","payload":{"thread_source":"subagent","source":{"subagent":{"parent":"x"}}}}""", false)]
    [InlineData("""{"type":"session_meta","payload":{"thread_source":"guardian_review"}}""", false)]
    [InlineData("""{"type":"session_meta","payload":{"source":"exec"}}""", true)]
    [InlineData("not json", true)]
    public void Only_threads_a_person_started_are_shown(string header, bool expected) =>
        Assert.Equal(expected, CodexLogic.IsUserThread(header, out _));

    [Fact]
    public void Index_names_threads_and_later_lines_win()
    {
        var names = CodexLogic.ParseIndex(new[]
        {
            """{"id":"a","thread_name":"First name","updated_at":"2026-06-12T14:02:31Z"}""",
            """{"id":"a","thread_name":"Renamed","updated_at":"2026-06-13T14:02:31Z"}""",
            "",
        });
        Assert.Equal("Renamed", names["a"]);
    }

    [Fact]
    public void Thread_id_comes_from_the_file_name() =>
        Assert.Equal("01a0b089-bcc6-77b3-a976-7decc8eb5eb1",
            CodexLogic.ThreadId(@"C:\x\rollout-2026-09-17T20-03-31-01a0b089-bcc6-77b3-a976-7decc8eb5eb1.jsonl"));

    [Fact]
    public void Scanner_shows_threads_written_while_codex_runs()
    {
        var root = Directory.CreateTempSubdirectory("codexwidget-test").FullName;
        try
        {
            var day = Directory.CreateDirectory(Path.Combine(root, "sessions", "2026", "12", "01")).FullName;
            string live = Path.Combine(day, "rollout-2026-12-01T10-00-00-11111111-1111-1111-1111-111111111111.jsonl");
            string sub = Path.Combine(day, "rollout-2026-12-01T10-00-01-22222222-2222-2222-2222-222222222222.jsonl");
            string old = Path.Combine(day, "rollout-2026-12-01T09-00-00-33333333-3333-3333-3333-333333333333.jsonl");
            File.WriteAllLines(live, new[] { Meta, Context, Started, ShellCall });
            File.WriteAllLines(sub, new[] { """{"type":"session_meta","payload":{"thread_source":"subagent"}}""", Started });
            File.WriteAllLines(old, new[] { Meta, Started, Complete });
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-3));
            File.WriteAllText(Path.Combine(root, "session_index.jsonl"),
                """{"id":"11111111-1111-1111-1111-111111111111","thread_name":"Fix the build"}""" + "\n");

            var scanner = new CodexScanner(root, () => new[] { DateTime.UtcNow.AddHours(-1) });
            var s = Assert.Single(scanner.Scan(DateTimeOffset.UtcNow));
            Assert.Equal("Fix the build", s.Name);
            Assert.Equal(SessionState.Working, s.State);
            Assert.Equal(SessionSource.Codex, s.Source);
            Assert.Equal("Shell · dotnet test -c Release", s.Detail);

            Assert.Empty(new CodexScanner(root, () => Array.Empty<DateTime>()).Scan(DateTimeOffset.UtcNow)); // Codex not running
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
