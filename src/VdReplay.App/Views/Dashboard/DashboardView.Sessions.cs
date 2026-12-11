using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Stats;

namespace VdReplay.App.Views.Dashboard;

/// <summary>Lista sesji dashboardu: wyszukiwarka (nazwa, symbol, tagi, notatki), filtry po symbolu i „Prop”, sortowanie, wiersze z mini-equity, menu sesji.</summary>
internal sealed partial class DashboardView
{
    // kolumny: sesja, symbol, okres, replayed, trades, WR, net R, PF, Sharpe, equity, prop, last opened, menu
    private static readonly double[] RowCols = [2.3, 0.8, 1, 0.8, 0.7, 0.6, 0.7, 0.6, 0.7, 1.3, 0.8, 1, -64];
    private static readonly string[] Heads = ["Session", "Symbol", "Period", "Replayed", "Trades", "WR", "Net R", "PF", "Sharpe", "Equity", "Prop", "Last opened", ""];
    internal static readonly (string Key, string Label)[] Sorts =
        [("opened", "Last opened"), ("name", "Name"), ("trades", "Trades"), ("netr", "Net R"), ("wr", "Win rate"), ("created", "Created")];

    private string SortKey => _vm?.Replay.Settings?.DashboardSort is { } s && Sorts.Any(x => x.Key == s) ? s : "opened";

    private Border SessionsCard(SessionLibrary lib)
    {
        var sp = new StackPanel();
        if (_all.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 26, 0, 26) };
            empty.Children.Add(new TextBlock { Text = "No sessions yet", FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            empty.Children.Add(Kit.Small("Start your first replay session — statistics appear here after your first trades.", Ink.Soft, 12.5));
            var b = Kit.Button("New session", "IconPlus", NewSession, "PrimaryButton");
            b.Height = 34; b.Width = 170; b.Margin = new Thickness(0, 14, 0, 0);
            empty.Children.Add(b);
            sp.Children.Add(empty);
            return Kit.Card(sp, 14);
        }
        sp.Children.Add(Toolbar());
        var head = Kit.Cols(RowCols);
        head.Margin = new Thickness(10, 14, 0, 6);
        for (var i = 0; i < Heads.Length; i++) head.Children.Add(Kit.At(Kit.Label(Heads[i]), i));
        sp.Children.Add(head);
        sp.Children.Add(new Border { Height = 1, Background = Ink.Line });
        _rows = new StackPanel();
        sp.Children.Add(_rows);
        FillRows(lib);
        return Kit.Card(sp, 14);
    }

    private Grid Toolbar()
    {
        var g = Kit.Cols(-280, 1, 0);
        var sb = new Grid();
        var box = new TextBox { Text = _search, Padding = new Thickness(28, 0, 8, 0), Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Search name, symbol, tags and notes" };
        var hint = Kit.Small("Search sessions, notes…", null, 12);
        hint.IsHitTestVisible = false; hint.Margin = new Thickness(30, 0, 0, 0); hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Visibility = _search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) =>
        {
            _search = box.Text; hint.Visibility = _search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_vm?.Replay.Library is { } l) FillRows(l);
        };
        sb.Children.Add(box); sb.Children.Add(hint);
        var ic = Kit.Icon("IconSearch", 14, Ink.Muted); ic.HorizontalAlignment = HorizontalAlignment.Left; ic.Margin = new Thickness(9, 0, 0, 0); ic.IsHitTestVisible = false;
        sb.Children.Add(ic);
        g.Children.Add(Kit.At(sb, 0));

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var names = new List<string> { "All" };
        names.AddRange(_all.SelectMany(e => e.Trades.Select(t => t.Symbol).Append(e.Info.Symbol)).Distinct().Order(StringComparer.Ordinal));
        if (_all.Any(e => e.Prop is not null)) names.Add("Prop");
        var buttons = new List<Button>();
        void Paint() { foreach (var b in buttons) { var on = (string)b.Tag == _filter; b.BorderBrush = on ? Ink.Profit : Ink.LineStrong; b.Foreground = on ? Ink.Profit : Ink.Soft; } }
        foreach (var n in names)
        {
            var b = new Button { Content = n, Tag = n, Height = 28, MinHeight = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0), Background = Brushes.Transparent, FontWeight = FontWeights.Normal };
            b.Click += (_, _) => { _filter = n; Paint(); if (_vm?.Replay.Library is { } l) FillRows(l); };
            buttons.Add(b); chips.Children.Add(b);
        }
        Paint();
        g.Children.Add(Kit.At(chips, 1));

        var sort = new Button { Style = Kit.Res<Style>("GhostButton"), Width = double.NaN, Padding = new Thickness(8, 0, 8, 0) };
        var st = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 0) };
        st.Children.Add(new TextBlock { Text = "Sort: " + Sorts.First(s => s.Key == SortKey).Label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        st.Children.Add(Kit.Icon("IconChevronDown", 13));
        sort.Content = st;
        sort.Click += (_, _) =>
        {
            var m = new ContextMenu { PlacementTarget = sort, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (k, l) in Sorts)
            {
                var mi = new MenuItem { Header = l, IsChecked = k == SortKey };
                mi.Click += (_, _) => { if (_vm?.Replay.Settings is { } s) { s.DashboardSort = k; _vm.Replay.MarkSettingsDirty(); } Refresh(); };
                m.Items.Add(mi);
            }
            m.IsOpen = true;
        };
        g.Children.Add(Kit.At(sort, 2));
        return g;
    }

    /// <summary>Sesje po filtrze, wyszukiwarce i sortowaniu.</summary>
    internal IEnumerable<SessionEntry> Visible(SessionLibrary lib)
    {
        var q = _all.Where(e => e.Matches(_search));
        if (_filter == "Prop") q = q.Where(e => e.Prop is not null);
        else if (_filter != "All") q = q.Where(e => e.Info.Symbol == _filter || e.Trades.Any(t => t.Symbol == _filter) || e.Symbol.Split('+').Contains(_filter));
        return SortKey switch
        {
            "name" => q.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase),
            "trades" => q.OrderByDescending(e => e.Trades.Count),
            "netr" => q.OrderByDescending(e => lib.StatsOf(e, Be).NetR),
            "wr" => q.OrderByDescending(e => lib.StatsOf(e, Be).WinRate),
            "created" => q.OrderByDescending(e => e.Info.CreatedUtc),
            _ => q.OrderByDescending(e => e.Info.ModifiedUtc),
        };
    }

    private void FillRows(SessionLibrary lib)
    {
        if (_rows is null) return;
        _rows.Children.Clear();
        var any = false;
        foreach (var e in Visible(lib))
        {
            any = true;
            _rows.Children.Add(Row(lib, e));
            if (_expanded == e.Id) _rows.Children.Add(new SessionReport(this, lib, e, Be));
            _rows.Children.Add(new Border { Height = 1, Background = Ink.Line });
        }
        if (!any) _rows.Children.Add(new TextBlock { Text = "No sessions match.", Foreground = Ink.Muted, Margin = new Thickness(12, 14, 0, 10) });
    }

    private Grid Row(SessionLibrary lib, SessionEntry e)
    {
        var st = lib.StatsOf(e, Be);
        var g = Kit.Cols(RowCols);
        g.MinHeight = 42; g.Background = Brushes.Transparent; g.Cursor = Cursors.Hand;
        var open = _expanded == e.Id;
        if (open) g.Background = Ink.B("HoverBrush");
        var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        name.Children.Add(Kit.Icon(open ? "IconChevronDown" : "IconChevronRight", 13, Ink.Muted));
        name.Children.Add(new TextBlock { Text = e.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (_vm?.Replay.Active?.Id == e.Id) name.Children.Add(new TextBlock { Text = " · open", Foreground = Ink.Profit, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        g.Children.Add(Kit.At(name, 0));
        void Cell(int c, string text, Brush? b = null)
        {
            var t = new TextBlock { Text = text, Foreground = b ?? Ink.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 };
            g.Children.Add(Kit.At(t, c));
        }
        Cell(1, e.Symbol);
        Cell(2, e.Period);
        Cell(3, (e.Activity.Estimated ? "≈ " : "") + Fmt.Hours(e.Activity.MarketSec));
        Cell(4, st.Count.ToString(CultureInfo.InvariantCulture));
        Cell(5, Fmt.Pct(st.Count > 0 ? st.WinRate : null));
        Cell(6, st.RTrades > 0 ? Fmt.R(st.NetR, true, false) : Fmt.Dash, st.RTrades > 0 ? Ink.Of(st.NetR) : Ink.Muted);
        Cell(7, Fmt.Ratio(st.ProfitFactor));
        Cell(8, Fmt.Ratio(st.Sharpe));
        g.Children.Add(Kit.At(new Sparkline { Height = 22, Margin = new Thickness(0, 0, 18, 0), Values = st.Equity().Select(p => p.R).ToList() }, 9));
        if (e.PropLabel is { } pl) g.Children.Add(Kit.At(Kit.Badge(pl, pl == "Passed" ? "AccentColor" : pl == "Failed" ? "LossColor" : "WarnColor"), 10));
        else Cell(10, Fmt.Dash, Ink.Muted);
        Cell(11, Opened(e.Info.ModifiedUtc));
        var acts = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var go = new Button { Style = Kit.Res<Style>("GhostButton"), Content = Kit.Icon("IconPlay", 15, Ink.Profit), ToolTip = "Open session (or double-click the row)", Width = 30 };
        go.Click += (_, ev) => { OpenSession(e.Id); ev.Handled = true; };
        var menu = new Button { Style = Kit.Res<Style>("GhostButton"), Content = Kit.Icon("IconDots", 16), ToolTip = "Session menu", Width = 28 };
        menu.Click += (_, ev) => { ShowMenu(menu, e); ev.Handled = true; };
        acts.Children.Add(go); acts.Children.Add(menu);
        g.Children.Add(Kit.At(acts, 12));
        var dbl = false;
        g.MouseLeftButtonDown += (_, ev) =>
        {
            if (ev.ClickCount != 2 || ev.OriginalSource is DependencyObject b && FindParent<Button>(b) is not null) return;
            dbl = true; ev.Handled = true;
            OpenSession(e.Id);   // dwuklik = otwórz sesję
        };
        g.MouseLeftButtonUp += (_, ev) =>
        {
            if (dbl) { dbl = false; return; }
            if (ev.OriginalSource is DependencyObject o && FindParent<Button>(o) is not null) return;
            _expanded = _expanded == e.Id ? null : e.Id;
            FillRows(lib);
        };
        g.MouseRightButtonUp += (_, ev) => { ShowMenu(g, e); ev.Handled = true; };
        g.MouseEnter += (_, _) => { if (_expanded != e.Id) g.Background = Ink.Alpha("HoverColor", 0.6); };
        g.MouseLeave += (_, _) => { if (_expanded != e.Id) g.Background = Brushes.Transparent; };
        return g;
    }

    internal static string Opened(DateTime utc)
    {
        var l = utc.ToLocalTime();
        var today = DateTime.Now.Date;
        if (l.Date == today) return "today " + l.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (l.Date == today.AddDays(-1)) return "yesterday";
        return l.Year == today.Year ? l.ToString("dd.MM", CultureInfo.InvariantCulture) : l.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    }

    // ───────────────────────── menu sesji ─────────────────────────
    internal void ShowMenu(FrameworkElement anchor, SessionEntry e)
    {
        var m = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        void Item(string text, string icon, Action a)
        {
            var mi = new MenuItem { Header = text, Icon = Kit.Icon(icon, 14) };
            mi.Click += (_, _) => a();
            m.Items.Add(mi);
        }
        Item("Open", "IconPlay", () => OpenSession(e.Id));
        Item("Rename", "IconEdit", () => Rename(e));
        Item("Duplicate (no trades)", "IconCopy", () => { _vm?.Replay.DuplicateSession(e.Id); Refresh(); });
        Item("Export (CSV + JSON)", "IconExport", () => Export(e));
        if (e.Info.DatesHidden)
            Item("Reveal dates (end blind mode)", "IconEye", () => _vm?.Replay.AskConfirm("Reveal dates", $"Show the dates of \"{e.Name}\"? Blind mode ends for this session for good.", "Reveal", () => { _vm.Replay.RevealDates(e.Info); Refresh(); }));
        m.Items.Add(new Separator());
        Item("Delete…", "IconTrash", () => Delete(e));
        m.IsOpen = true;
    }

    internal void OpenSession(string id) { if (_vm is not null) _ = _vm.OpenSessionByIdAsync(id); }

    private void Rename(SessionEntry e) =>
        _vm?.Replay.AskText("Rename session", "Name", e.Name, "Rename", n => { _vm.Replay.RenameSession(e.Id, n); Refresh(); });

    private void Delete(SessionEntry e) =>
        _vm?.Replay.AskConfirm("Delete session", $"Move \"{e.Name}\" to the Recycle Bin? Trades, screenshots and notes go with it; you can restore the folder from the Recycle Bin.", "Delete",
            async () => { await _vm.Replay.DeleteSessionAsync(e.Id); if (_expanded == e.Id) _expanded = null; Refresh(); });

    private void Export(SessionEntry e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Export trades of \"" + e.Name + "\"" };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var csv = ReplayViewModel.ExportSession(e.Dir, e.Name, d.FolderName);
            _vm?.Replay.AskConfirm("Export", csv is null ? "This session has no trades to export." : $"Saved {System.IO.Path.GetFileName(csv)} and the JSON file to {d.FolderName}.", "OK", () => { });
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { CrashLog.Write("Export session", ex); }
    }

    /// <summary>Zmiana progu BE (raport sesji → Apply): zapis w ustawieniach i przeliczenie widoku.</summary>
    internal void ApplyBe(double be)
    {
        if (_vm?.Replay.Settings is not { } s) return;
        s.StatsBeThreshold = Math.Clamp(be, 0, 10);
        _vm.Replay.MarkSettingsDirty();
        var off = _scroll.VerticalOffset;
        Refresh();
        _scroll.ScrollToVerticalOffset(off);
    }

    internal SessionLibrary? Lib => _vm?.Replay.Library;
    internal IReadOnlyList<VdReplay.Core.Charting.SessionDef>? MarketSessions => _vm?.Charts.ChartOptions.Sessions;
    internal ShellViewModel? Vm => _vm;

    /// <summary>Zrzuty: rozwija wiersz sesji.</summary>
    internal void Expand(string? id) { _expanded = id; if (Lib is { } l) FillRows(l); }

    internal void SelectTab(string id, int tab) { SessionReport.SetTab(id, tab); if (Lib is { } l) FillRows(l); }
}
