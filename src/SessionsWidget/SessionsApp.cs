using TaskbarWidget;

namespace SessionsWidget;

/// <summary>
/// Taskbar layout:  ✻ 2   ✓ 1   ☾ 4        or, while Codex has threads open:   Claude Code  │ Codex
///                                                                            ✻ 2  ✓ 1  ☾ 4 │ ✻ 1  ✓ 0  ☾ 0
/// Working (animated spark), ready (finished and waiting for you) and idle sessions, per coding agent.
/// Hovering a group expands a card listing its sessions and what each one is doing.
/// </summary>
public sealed class SessionsApp
{
    const string AppName = "SessionsWidget";
    const float IconSize = 16, CardWidth = 300, HeaderH = 22, RowH = 36, MoreH = 18;
    const int MaxRows = 8;
    static readonly Color Coral = Color.Hex("#D97757");
    static readonly TextStyle CountStyle = new(13, 600);
    static readonly TextStyle LabelStyle = new(9.5f, 600);
    const float LabelH = 12;
    static readonly TextStyle HeaderStyle = new(13, 600);
    static readonly TextStyle NameStyle = new(12.5f, 600);
    static readonly TextStyle DetailStyle = new(11.5f);

    readonly SessionsConfig _config = new();
    readonly SessionScanner _scanner = new();
    readonly CodexScanner _codex = new();
    Widget _widget = null!;
    IReadOnlyList<Session> _sessions = Array.Empty<Session>();
    bool _loaded;
    int _scanning;
    int _refreshTimer, _refreshSeconds;
    HashSet<string> _readyIds = new();
    double _pulseUntil; // Graphics.Now when the "new ready session" pulse ends

    public void Start()
    {
        AppKit.SetStartWithWindows("ClaudeWidget", false); // the name before v2
        AppKit.SetStartWithWindows(AppName, _config.StartWithWindows);

        // "Claude" is the widget's internal id (window class, taskbar order, monitor, log name); it predates
        // the SessionsWidget name and is kept so an upgrade stays where it was.
        _widget = new Widget("Claude", Build, new WidgetOptions
        {
            Menu = BuildMenu,
            DrawIcon = (g, size) => DrawSpark(g, size / 2, size / 2, size / 2, Coral, 0, animated: false),
        });
        _widget.Show();

        _refreshSeconds = _config.RefreshSeconds;
        _refreshTimer = _widget.SetInterval(TimeSpan.FromSeconds(_refreshSeconds), Refresh);
        _widget.Resumed += Refresh;
        Refresh();
    }

    // ── Data ────────────────────────────────────────────────────────────

    void Refresh()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        _config.Reload();
        if (_config.RefreshSeconds != _refreshSeconds)
        {
            _widget.ClearTimer(_refreshTimer);
            _refreshSeconds = _config.RefreshSeconds;
            _refreshTimer = _widget.SetInterval(TimeSpan.FromSeconds(_refreshSeconds), Refresh);
        }
        _scanner.ReadyWindow = _codex.ReadyWindow = TimeSpan.FromMinutes(_config.ReadyMinutes);
        bool withCodex = _config.ShowCodex;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            List<Session>? result = null;
            var now = DateTimeOffset.Now;
            try { result = _scanner.Scan(now); }
            catch { /* a file vanished mid-scan or similar: keep the last result, try again next tick */ }
            if (result != null && withCodex)
            {
                try { result.AddRange(_codex.Scan(now)); }
                catch { /* same for Codex: show the Claude sessions anyway */ }
            }

            _widget.Post(() =>
            {
                _scanning = 0;
                if (result == null) return;
                var ready = result.Where(s => s.State == SessionState.Ready).Select(s => s.Id).ToHashSet();
                if (_loaded && ready.Any(id => !_readyIds.Contains(id))) _pulseUntil = Graphics.Now + 6; // something just finished
                _readyIds = ready;
                _sessions = result;
                _loaded = true;
                _widget.Invalidate();
            });
        });
    }

    // ── Taskbar ─────────────────────────────────────────────────────────

    void Build(Ui ui)
    {
        ui.Spacing = 2;
        var theme = ui.Theme;
        var now = DateTimeOffset.Now;

        // Codex gets its own group only while it has threads open, so the usual look stays one compact row.
        bool split = _sessions.Any(s => s.Source == SessionSource.Codex);
        AddGroup(ui, SessionSource.Claude, split ? "Claude Code" : null, now, theme);
        if (split)
        {
            ui.Gap(5);
            ui.Custom(1, 34, (g, _) => g.Line(0.5f, 4, 0.5f, 30, theme.TextTertiary.WithOpacity(0.55f), 1));
            ui.Gap(5);
            AddGroup(ui, SessionSource.Codex, "Codex", now, theme);
        }

        var body = string.Join("\n", new[] { SessionSource.Claude, SessionSource.Codex }
            .Where(src => src == SessionSource.Claude || split)
            .Select(src => $"{SourceName(src)}: {Count(src, SessionState.Working)} working · {Count(src, SessionState.Ready)} ready · {Count(src, SessionState.Idle)} idle"));
        ui.Tooltip("Coding sessions", body);
        ui.OnClick(Refresh);
    }

    /// <summary>Working / ready / idle chips for one agent, with an optional small label above them.</summary>
    void AddGroup(Ui ui, SessionSource source, string? label, DateTimeOffset now, Theme theme)
    {
        bool first = true;
        foreach (var state in new[] { SessionState.Working, SessionState.Ready, SessionState.Idle })
        {
            var group = _sessions.Where(s => s.Source == source && s.State == state).ToList();
            int count = group.Count;
            string text = _loaded ? count.ToString() : "·";
            var (tw, th) = ui.MeasureText(text, CountStyle);
            var (zw, _) = ui.MeasureText("0", CountStyle);
            float w = MathF.Ceiling(6 + IconSize + 5 + MathF.Max(tw, zw) + 7), chipH = 26;
            float top = label != null ? LabelH : 0, h = top + chipH;
            string? groupLabel = first ? label : null; // drawn by the first chip, spanning the group
            first = false;

            ui.Custom(w, h, (g, st) =>
            {
                if (groupLabel != null) g.Text(groupLabel, 6, -1, LabelStyle, theme.TextSecondary);
                if (st.Hover > 0.001f) g.FillRoundRect(0, top, w, chipH, 5, theme.HoverFill.WithOpacity(st.Hover));
                float cy = top + chipH / 2;
                DrawIcon(g, state, 6 + IconSize / 2, cy, count, theme);
                var color = count > 0 ? theme.Text : theme.TextTertiary;
                g.Text(text, 6 + IconSize + 5, MathF.Round(cy - th / 2), CountStyle, color);
            })
            .Flyout(CardWidth, CardHeight(count), g => DrawCard(g, state, source, label != null, group, now, theme))
            .OnClick(Refresh);
        }
    }

    int Count(SessionSource src, SessionState s) => _sessions.Count(x => x.Source == src && x.State == s);

    static string SourceName(SessionSource s) => s == SessionSource.Codex ? "Codex" : "Claude Code";

    void DrawIcon(Graphics g, SessionState state, float cx, float cy, int count, Theme theme)
    {
        switch (state)
        {
            case SessionState.Working:
                DrawSpark(g, cx, cy, IconSize / 2, count > 0 ? Coral : theme.TextTertiary, g.Time, animated: count > 0);
                if (count > 0) g.RequestFrame();
                break;
            case SessionState.Ready:
                float pulse = 0;
                if (count > 0 && g.Time < _pulseUntil)
                {
                    pulse = (float)((g.Time * 1.4) % 1.0);
                    g.RequestFrame();
                }
                DrawCheck(g, cx, cy, count > 0 ? theme.Success : theme.TextTertiary, pulse, theme);
                break;
            default:
                DrawMoon(g, cx, cy, count > 0 ? theme.TextSecondary : theme.TextTertiary);
                break;
        }
    }

    /// <summary>An eight-ray spark; while working, it turns slowly and its rays breathe one after another.</summary>
    static void DrawSpark(Graphics g, float cx, float cy, float r, Color color, double time, bool animated)
    {
        double turn = animated ? time * 1.3 : 0;
        for (int i = 0; i < 8; i++)
        {
            double a = turn + i * Math.PI / 4;
            float wave = animated ? 0.5f + 0.5f * MathF.Sin((float)(time * 7 - i * Math.PI / 4)) : (i % 2 == 0 ? 1 : 0.55f);
            float inner = r * 0.2f, outer = r * (0.55f + 0.42f * wave);
            float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a);
            g.Line(cx + ca * inner, cy + sa * inner, cx + ca * outer, cy + sa * outer, color.WithOpacity(0.65f + 0.35f * wave), 1.9f);
        }
    }

    /// <summary>A filled circle with a check; a ring ripples out of it for a few seconds when a session finishes.</summary>
    static void DrawCheck(Graphics g, float cx, float cy, Color color, float pulse, Theme theme)
    {
        if (pulse > 0) g.StrokeCircle(cx, cy, 6.5f + 4 * pulse, color.WithOpacity(0.7f * (1 - pulse)), 1.5f);
        g.FillCircle(cx, cy, 6.5f, color);
        var mark = theme.IsDark ? Color.Hex("#1C1C1C") : Color.White;
        g.Line(cx - 3.2f, cy + 0.2f, cx - 0.9f, cy + 2.5f, mark, 1.7f);
        g.Line(cx - 0.9f, cy + 2.5f, cx + 3.3f, cy - 2.3f, mark, 1.7f);
    }

    /// <summary>A crescent moon, drawn as an arc that's thickest in the middle.</summary>
    static void DrawMoon(Graphics g, float cx, float cy, Color color)
    {
        const int steps = 18;
        double a0 = Math.PI * 0.35, a1 = Math.PI * 1.65; // around the left side
        float r = 5f;
        for (int i = 0; i < steps; i++)
        {
            double t0 = (double)i / steps, t1 = (double)(i + 1) / steps;
            double b0 = a0 + (a1 - a0) * t0, b1 = a0 + (a1 - a0) * t1;
            float thick = 0.9f + 3.1f * MathF.Sin((float)(Math.PI * (t0 + t1) / 2));
            float off = (thick - 0.9f) * 0.45f; // the inner edge curves in, so the body sits left of the arc
            g.Line(cx + (float)Math.Cos(b0) * (r - off), cy - (float)Math.Sin(b0) * (r - off),
                   cx + (float)Math.Cos(b1) * (r - off), cy - (float)Math.Sin(b1) * (r - off), color, thick);
        }
    }

    // ── Hover card ──────────────────────────────────────────────────────

    static float CardHeight(int count) =>
        count == 0 ? HeaderH + 22 : HeaderH + 4 + Math.Min(count, MaxRows) * RowH + (count > MaxRows ? MoreH : 0);

    void DrawCard(Graphics g, SessionState state, SessionSource source, bool named, List<Session> group, DateTimeOffset now, Theme theme)
    {
        var (title, accent, empty) = state switch
        {
            SessionState.Working => ("Working", Coral, "Nothing is running right now"),
            SessionState.Ready => ("Ready for you", theme.Success, "Nothing is waiting for you"),
            _ => ("Idle", theme.TextSecondary, "No idle sessions"),
        };
        if (named) title = $"{SourceName(source)} · {title}"; // split view: say whose sessions these are

        DrawIcon(g, state, IconSize / 2, HeaderH / 2 - 1, group.Count, theme);
        var (_, hh) = g.MeasureText(title, HeaderStyle);
        g.Text(title, IconSize + 7, MathF.Round(HeaderH / 2 - 1 - hh / 2), HeaderStyle, theme.Text);
        string countText = group.Count.ToString();
        var (cw, _) = g.MeasureText(countText, HeaderStyle);
        g.Text(countText, CardWidth - cw, MathF.Round(HeaderH / 2 - 1 - hh / 2), HeaderStyle, theme.TextSecondary);

        if (group.Count == 0)
        {
            g.Text(empty, 0, HeaderH + 3, DetailStyle, theme.TextSecondary);
            return;
        }

        float y = HeaderH + 4;
        foreach (var s in group.Take(MaxRows))
        {
            g.FillCircle(4, y + 8.5f, 3, accent);

            // How long it has been working / waiting / idle, right-aligned on the name line so it never gets cut.
            string ago = SessionLogic.Ago(now - s.Since);
            var (aw, _) = g.MeasureText(ago, DetailStyle);
            g.Text(ago, CardWidth - aw, y + 1.5f, DetailStyle, theme.TextTertiary);
            g.Text(Fit(g, s.Name, NameStyle, CardWidth - 14 - aw - 8), 14, y, NameStyle, theme.Text);

            string detail = state switch
            {
                SessionState.Working => s.Detail ?? "Working",
                SessionState.Ready => s.Detail ?? "Finished",
                _ => SessionLogic.FolderName(s.Folder) ?? "Idle",
            };
            g.Text(Fit(g, detail, DetailStyle, CardWidth - 14), 14, y + 17, DetailStyle, theme.TextSecondary);
            y += RowH;
        }
        if (group.Count > MaxRows)
            g.Text($"+{group.Count - MaxRows} more", 14, y, DetailStyle, theme.TextTertiary);
    }

    /// <summary>Cuts <paramref name="text"/> with an ellipsis to fit <paramref name="max"/> DIPs.</summary>
    static string Fit(Graphics g, string text, TextStyle style, float max)
    {
        if (g.MeasureText(text, style).Width <= max) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (g.MeasureText(text[..mid].TrimEnd() + "…", style).Width <= max) lo = mid; else hi = mid - 1;
        }
        return text[..lo].TrimEnd() + "…";
    }

    // ── Menu ────────────────────────────────────────────────────────────

    void BuildMenu(MenuBuilder m)
    {
        m.Item("Refresh now", Refresh)
         .Item("Edit settings…", () => { _config.EnsureFile(); AppKit.Open(_config.FilePath); })
         .Separator()
         .Check("Start with Windows", _config.StartWithWindows, () =>
         {
             bool enabled = !_config.StartWithWindows;
             _config.SetStartWithWindows(enabled);
             AppKit.SetStartWithWindows(AppName, enabled);
         });
    }
}
