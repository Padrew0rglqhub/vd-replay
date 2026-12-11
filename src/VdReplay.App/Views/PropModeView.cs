using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.App.Views;

/// <summary>
/// zębatka (Trade panel) → „Prop mode”: włącznik, zasady challenge'u w grupach (puste pole = bez limitu) i szablony usera
/// (Save as template, Load, Rename, Delete, Import…, Export… — pliki &lt;data&gt;/prop-templates/*.json, zero wbudowanych).
/// Pola edytują szkic; „Apply rules” przenosi go na konto SIM, włącznik startuje / wyłącza challenge, „Reset challenge” zaczyna od nowa.
/// </summary>
internal sealed class PropModeView : UserControl
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private readonly TradingHub _hub;
    private readonly SettingsKit _k;
    private readonly ComboBox _list = new() { Width = 190 };
    private readonly TextBox _name = new() { Width = 190, TextAlignment = TextAlignment.Left, MaxLength = 60 };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private PropRules _draft;

    /// <summary>Pytanie o zgodę (zrzuty podmieniają na „tak”).</summary>
    internal Func<string, bool> Confirm { get; set; }

    public PropModeView(TradingHub hub)
    {
        _hub = hub;
        _draft = hub.Broker?.PropRules ?? new PropRules();
        Confirm = msg => MessageBox.Show(Window.GetWindow(this), msg, "Prop mode", MessageBoxButton.OKCancel) == MessageBoxResult.OK;
        Foreground = Res<Brush>("TextBrush");
        FontFamily = Res<FontFamily>("UiFont");
        FontSize = 12.5;
        _name.Style = Res<Style>("SettingsNum");
        var body = new StackPanel { Margin = new Thickness(20, 14, 20, 16), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        _k = new SettingsKit(body, () => { }) { Building = true };
        Build();
        _k.Building = false;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        _hub.Updated += RefreshState;
        Unloaded += (_, _) => _hub.Updated -= RefreshState;
    }

    /// <summary>Szkic zasad w formularzu (zrzuty i testy).</summary>
    internal PropRules Draft => _draft;

    private void Build()
    {
        var k = _k;
        k.Title("Prop mode", "Challenge rules on the SIM account. Empty field = no limit. Simulation only - no broker, no real orders.");
        k.Row("Prop mode", k.Switch(() => _hub.PropOn, on => { if (on) StartChallenge(); else _hub.StopProp(); }));
        k.Add(_status);

        k.Section("Templates");
        k.Row("Saved templates", _list);
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is string s) _name.Text = s; };
        k.Add(Buttons(("Load", LoadTemplate), ("Delete", DeleteTemplate), ("Import…", ImportTemplate), ("Export…", ExportTemplate)));
        k.Row("Template name", _name);
        k.Add(Buttons(("Save as template", SaveTemplate), ("Rename", RenameTemplate)));
        FillList();

        k.Section("Account and target");
        k.Row("Account size (start balance)", Money(() => _draft.AccountSize, v => _draft.AccountSize = v));
        k.Row("Profit target", Money(() => _draft.ProfitTarget, v => _draft.ProfitTarget = v));

        k.Section("Max loss");
        k.Row("Max loss", Money(() => _draft.MaxLoss, v => _draft.MaxLoss = v));
        k.Row("Drawdown", k.Segment(
            ("Static", () => _draft.Drawdown == DrawdownKind.Static, () => _draft.Drawdown = DrawdownKind.Static),
            ("Intraday trailing", () => _draft.Drawdown == DrawdownKind.IntradayTrailing, () => _draft.Drawdown = DrawdownKind.IntradayTrailing),
            ("EOD trailing", () => _draft.Drawdown == DrawdownKind.EodTrailing, () => _draft.Drawdown = DrawdownKind.EodTrailing)));
        k.Row("Trailing stops at balance", Money(() => _draft.TrailingStopsAt, v => _draft.TrailingStopsAt = v));
        k.Note("Static: floor = start - max loss. Intraday trailing: the floor follows the highest equity, open profit included. " +
               "EOD trailing: the floor follows the highest balance at the end of a trading day (17:00 New York).");

        k.Section("Daily loss");
        k.Row("Daily loss limit", Money(() => _draft.DailyLossLimit, v => _draft.DailyLossLimit = v));
        k.Note("Counted from the balance at the start of the trading day, open position included. When hit: positions close, orders are cancelled, trading is locked until 17:00 New York.");

        k.Section("Passing the challenge");
        k.Row("Consistency: best day at most", Opt(() => _draft.ConsistencyPercent, v => _draft.ConsistencyPercent = v, "% of profit"));
        k.Row("Minimum trading days", OptInt(() => _draft.MinTradingDays, v => _draft.MinTradingDays = v is { } d ? (int)Math.Round(d) : null, "days"));

        k.Section("Position and hours");
        k.Row("Max mini contracts (NQ, ES, GC)", OptInt(() => _draft.MaxMini, v => _draft.MaxMini = v is { } d ? (int)Math.Round(d) : null, ""));
        k.Row("Max micro contracts (MNQ, MES, MGC)", OptInt(() => _draft.MaxMicro, v => _draft.MaxMicro = v is { } d ? (int)Math.Round(d) : null, ""));
        k.Row("Trading hours (New York)", Hours());
        k.SwitchRow("Close positions at the end of the trading day", () => _draft.NoOvernight, v => _draft.NoOvernight = v);

        k.Section("Chart");
        k.SwitchRow("Drawdown floor line on the chart", () => _hub.Settings.PropFloorLine, v => { _hub.Settings.PropFloorLine = v; _hub.TouchSettings(); });

        var acts = Buttons(("Apply rules", ApplyRules), ("Reset challenge", ResetChallenge));
        acts.Margin = new Thickness(0, 16, 0, 0);
        k.Add(acts);
        RefreshState();
    }

    private void RefreshState()
    {
        var st = _hub.PropStatus;
        _status.Text = !_hub.HasSession ? "Open a replay session first."
            : st is null ? "Prop mode is off. Fill in the rules (or load a template) and switch it on."
            : $"Challenge: {st.StatusText}. Changing the account size starts the challenge again.";
        _status.Foreground = Res<Brush>(st?.Phase switch { PropPhase.Failed => "DangerBrush", PropPhase.Locked => "WarnBrush", PropPhase.Passed => "AccentBrush", _ => "MutedBrush" });
        var was = _k.Building; _k.Building = true;
        _k.Refresh();
        _k.Building = was;
    }

    // ───────────────────────── akcje ─────────────────────────

    private void StartChallenge()
    {
        if (_hub.AccountTouched && !Confirm("Starting a challenge resets the SIM account: balance to the account size, closed trades and open positions are removed. Continue?"))
        { RefreshState(); return; }
        _hub.StartProp(_draft);
        RefreshState();
    }

    private void ApplyRules()
    {
        if (!_hub.PropOn) { StartChallenge(); return; }
        var restart = _draft.AccountSize is { } size && _hub.Broker is { } b && Math.Abs(size - b.StartBalance) > 1e-9;
        if (restart && _hub.AccountTouched && !Confirm("A new account size starts the challenge again: closed trades and open positions are removed. Continue?")) return;
        _hub.UpdatePropRules(_draft);
        RefreshState();
    }

    private void ResetChallenge()
    {
        if (!_hub.PropOn) return;
        if (!Confirm("Reset the challenge? Balance goes back to the start, closed trades and open positions are removed.")) return;
        _hub.ResetChallenge();
        RefreshState();
    }

    private void FillList(string? select = null)
    {
        _list.Items.Clear();
        if (_hub.Templates is not { } cat) return;
        foreach (var t in cat.All) _list.Items.Add(t.Name);
        if (select is not null) _list.SelectedItem = cat.Find(select)?.Name;
        if (_list.SelectedItem is null && _list.Items.Count > 0) _list.SelectedIndex = 0;
        if (_list.Items.Count == 0) _name.Text = "";
    }

    private PropTemplate? Selected => _list.SelectedItem is string s ? _hub.Templates?.Find(s) : null;

    private void Try(Action a)
    {
        try { a(); }
        catch (Exception ex) when (ex is PropTemplateException or System.IO.IOException or UnauthorizedAccessException) { Say(ex.Message, true); }
    }

    private void Say(string text, bool error) { _status.Text = text; _status.Foreground = Res<Brush>(error ? "DangerBrush" : "MutedBrush"); }

    internal void SaveTemplate() => Try(() =>
    {
        if (_hub.Templates is not { } cat) return;
        var name = _name.Text.Trim();
        if (cat.Find(name) is not null && !Confirm($"Replace the template \"{name}\"?")) return;
        var t = cat.Save(name, _draft);
        FillList(t.Name);
        Say($"Saved template \"{t.Name}\"", false);
    });

    internal void LoadTemplate()
    {
        if (Selected is not { } t) { Say("Pick a template first", true); return; }
        _draft = t.Rules.Clone();
        RefreshState();
        Say($"Loaded \"{t.Name}\" into the form - Apply rules or switch Prop mode on to use it", false);
    }

    private void RenameTemplate() => Try(() =>
    {
        if (Selected is not { } t || _hub.Templates is not { } cat) { Say("Pick a template first", true); return; }
        cat.Rename(t, _name.Text);
        FillList(t.Name);
    });

    private void DeleteTemplate() => Try(() =>
    {
        if (Selected is not { } t || _hub.Templates is not { } cat) { Say("Pick a template first", true); return; }
        if (!Confirm($"Delete the template \"{t.Name}\"?")) return;
        cat.Delete(t);
        FillList();
    });

    private void ImportTemplate()
    {
        if (_hub.Templates is not { } cat) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "VD Replay prop template (*.json)|*.json", Title = "Import prop template" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Try(() => { var t = cat.Import(dlg.FileName); FillList(t.Name); Say($"Imported \"{t.Name}\"", false); });
    }

    private void ExportTemplate()
    {
        if (Selected is not { } t) { Say("Pick a template first", true); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "VD Replay prop template (*.json)|*.json", Title = "Export prop template", FileName = PropTemplates.SafeFileName(t.Name) + ".json" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Try(() => PropTemplates.Export(t, dlg.FileName));
    }

    // ───────────────────────── pola ─────────────────────────

    private static StackPanel Buttons(params (string Text, Action Click)[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (t, c) in items)
        {
            var b = new Button { Content = t, MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), Focusable = false };
            b.Click += (_, _) => c();
            p.Children.Add(b);
        }
        return p;
    }

    private Grid Money(Func<double?> get, Action<double?> set) => Opt(get, set, "$");

    /// <summary>Pole liczby opcjonalnej: puste = bez limitu (podpowiedź „no limit”), zła wartość wraca do poprzedniej.</summary>
    private Grid Opt(Func<double?> get, Action<double?> set, string unit, bool integer = false)
    {
        var unitW = unit.Length == 0 ? 0 : Math.Ceiling(unit.Length * 6.2) + 6;
        var width = 130 + unitW;
        string Show() => get() is { } v ? v.ToString(integer ? "0" : "0.##", Inv) : "";
        var tb = new TextBox { Style = Res<Style>("SettingsNum"), Width = width, Text = Show(), Padding = new Thickness(8, 0, 8 + unitW, 0) };
        var hint = new TextBlock { Text = "no limit", Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 1) };
        void Hint() => hint.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        void Commit()
        {
            var s = tb.Text.Trim().Replace(" ", "").Replace(",", integer ? "" : ".");
            if (s.Length == 0) set(null);
            else if (double.TryParse(s, NumberStyles.Float, Inv, out var v) && double.IsFinite(v) && v >= 0) set(integer ? Math.Round(v) : v);
            tb.Text = Show(); Hint();
        }
        tb.TextChanged += (_, _) => Hint();
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
        _k.OnRefresh(() => { if (!tb.IsKeyboardFocused) { tb.Text = Show(); Hint(); } });
        var g = new Grid { Width = width };
        g.Children.Add(tb); g.Children.Add(hint);
        if (unitW > 0) g.Children.Add(new TextBlock { Text = unit, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 1) });
        return g;
    }

    private Grid OptInt(Func<int?> get, Action<double?> set, string unit) => Opt(() => get() is { } v ? v : null, set, unit, integer: true);

    /// <summary>Godziny od–do (HH:mm, NY); oba puste = bez ograniczenia.</summary>
    private StackPanel Hours()
    {
        TextBox Field(Func<TimeOnly?> get, Action<TimeOnly?> set)
        {
            string Show() => get() is { } t ? t.ToString("HH:mm", Inv) : "";
            var tb = new TextBox { Style = Res<Style>("SettingsNum"), Width = 64, Text = Show(), ToolTip = "HH:mm, New York time; empty = no limit" };
            void Commit()
            {
                var s = tb.Text.Trim();
                if (s.Length == 0) set(null);
                else if (TimeOnly.TryParseExact(s, ["H:mm", "HH:mm", "Hmm", "HHmm"], Inv, DateTimeStyles.None, out var t)) set(t);
                tb.Text = Show();
            }
            tb.LostFocus += (_, _) => Commit();
            tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
            _k.OnRefresh(() => { if (!tb.IsKeyboardFocused) tb.Text = Show(); });
            return tb;
        }
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(Field(() => _draft.HoursFrom, v => _draft.HoursFrom = v));
        p.Children.Add(new TextBlock { Text = "–", Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) });
        p.Children.Add(Field(() => _draft.HoursTo, v => _draft.HoursTo = v));
        p.Children.Add(new TextBlock { Text = "NY", Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        return p;
    }
}

/// <summary>Okno „Prop mode” (jedno na raz, bez paska systemowego — jak zębatka → Appearance).</summary>
internal sealed class PropModeWindow : Window
{
    private static PropModeWindow? _current;

    public static void Open(Window? owner, TradingHub hub)
    {
        if (_current is { IsLoaded: true } w) { w.Activate(); return; }
        _current = new PropModeWindow(hub) { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
    }

    private PropModeWindow(TradingHub hub)
    {
        Width = 640; Height = 820; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 520; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "Prop mode";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        Content = AiSettingsWindow.Frame(new PropModeView(hub), "Prop mode", Close, DragMove);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }
}
