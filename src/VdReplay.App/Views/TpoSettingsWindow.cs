using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Charting;
using VdReplay.Core.Tpo;

namespace VdReplay.App.Views;

/// <summary>Listy wyboru ustawień TPO.</summary>
internal static class TpoLists
{
    public static readonly (TpoPeriod, string)[] BuildPeriods = [(TpoPeriod.Minute, "Minute"), (TpoPeriod.Hour, "Hour"), (TpoPeriod.Day, "Day")];
    public static readonly (TpoPeriod, string)[] Periods = [(TpoPeriod.Minute, "Minute"), (TpoPeriod.Hour, "Hour"), (TpoPeriod.Day, "Day"), (TpoPeriod.Week, "Week"), (TpoPeriod.Month, "Month")];
    public static readonly (TpoColoring, string)[] ColoringsA = [(TpoColoring.SingleColor, "Single color"), (TpoColoring.UpDownProfile, "Up/Down profile"), (TpoColoring.UpDownBars, "Up/Down bars"), (TpoColoring.HeatMap, "Heat map")];
    public static readonly (TpoPoc, string)[] PocTypes = [(TpoPoc.None, "None"), (TpoPoc.Final, "Final"), (TpoPoc.Migrating, "Migrating"), (TpoPoc.FinalMigrating, "Final & Migrating")];
    public static readonly (TpoMarker, string)[] Markers = [(TpoMarker.Arrow, "Arrow"), (TpoMarker.LetterBack, "Letters/Boxes"), (TpoMarker.ArrowOutside, "Arrow outside")];
    public static readonly (TpoOutOfVa, string)[] OutOfVa = [(TpoOutOfVa.None, "None"), (TpoOutOfVa.Shadow, "Shadow"), (TpoOutOfVa.CustomColor, "Custom color")];
    public static readonly (TpoIbStyle, string)[] IbStyles = [(TpoIbStyle.Area, "Area"), (TpoIbStyle.Bar, "Bar")];

    public static readonly (TpoColoring, string)[] ColoringsB = [(TpoColoring.DeltaProfile, "Delta profile"), (TpoColoring.DeltaPrice, "Delta price"), (TpoColoring.DeltaBars, "Delta bars"),
        (TpoColoring.VolumeProfile, "Volume profile"), (TpoColoring.VolumePrice, "Volume price"), (TpoColoring.VolumeBars, "Volume bars")];
    public static IEnumerable<(TpoColoring, string)> Colorings => [.. ColoringsA, .. ColoringsB];
    public static readonly (TpoLines, string)[] LineModes = [(TpoLines.None, "None"), (TpoLines.EndOfProfile, "End of profile"), (TpoLines.UntilIntersection, "Until intersection"), (TpoLines.Ray, "Ray")];
    public static readonly (LineKind, string)[] LineStyles = [(LineKind.Solid, "Solid"), (LineKind.Dash, "Dash"), (LineKind.Dot, "Dot"), (LineKind.DashDot, "Dash dot")];
    public static readonly (VdReplay.Core.OrderFlow.VaField, string)[] Fields = [(VdReplay.Core.OrderFlow.VaField.Volume, "Volume"), (VdReplay.Core.OrderFlow.VaField.BuyVolume, "Buy volume"),
        (VdReplay.Core.OrderFlow.VaField.SellVolume, "Sell volume"), (VdReplay.Core.OrderFlow.VaField.Delta, "Delta"), (VdReplay.Core.OrderFlow.VaField.Trades, "Trades")];
    public static readonly (TpoEachBar, string)[] EachBar = [(TpoEachBar.None, "None"), (TpoEachBar.Open, "Open"), (TpoEachBar.Close, "Close"), (TpoEachBar.Halfback, "Halfback (HL/2)"),
        (TpoEachBar.CloseAndOpen, "Close & Open"), (TpoEachBar.CloseOpenHalfback, "Close & Open & HL/2")];
    public static readonly (TpoEachBarType, string)[] EachBarTypes = [(TpoEachBarType.Dash, "Dash"), (TpoEachBarType.LetterBack, "Letters/Boxes")];
}

/// <summary>
/// Okienka paska TPO (§7.1.3): AGGREGATION — zmiany czekają na „Apply” (walidacja: build from mniejsze od profilu i jego dzielnik), STYLE — zmiany od razu.
/// W każdym „All settings” otwiera pełne okno ustawień panelu.
/// </summary>
internal static class TpoQuickViews
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    public static Border Build(ChartViewModel vm, string kind, Action close, Action allSettings, Action<TpoSettings>? preset = null)
    {
        var p = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        var card = new Border
        {
            Style = Res<Style>("Card"), Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), Width = 336, Child = p,
        };
        TextElement(card);
        if (kind == "style") BuildStyle(vm, p, allSettings);
        else if (kind == "volume") BuildVolume(vm, p, allSettings);
        else BuildAggregation(vm, p, close, allSettings, preset);
        return card;
    }

    private static void TextElement(FrameworkElement e)
    {
        TextBlock.SetForeground(e, Res<Brush>("TextBrush"));
        TextBlock.SetFontFamily(e, Res<FontFamily>("UiFont"));
        TextBlock.SetFontSize(e, 12.5);
    }

    private static void BuildAggregation(ChartViewModel vm, StackPanel p, Action close, Action allSettings, Action<TpoSettings>? preset)
    {
        var cur = vm.Tpo!;
        var d = cur.Clone();
        preset?.Invoke(d);
        var err = new TextBlock { Foreground = Res<Brush>("DangerBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        SettingsKit k = null!;
        var apply = new Button { Content = "Apply", MinHeight = 28, Padding = new Thickness(14, 3, 14, 3), Style = Res<Style>("PrimaryButton") };
        var all = new Button { Content = "All settings", MinHeight = 28, Padding = new Thickness(12, 3, 12, 3) };
        bool Dirty() => d.BuildValue != cur.BuildValue || d.BuildPeriod != cur.BuildPeriod || d.ProfileValue != cur.ProfileValue || d.ProfilePeriod != cur.ProfilePeriod
                        || d.HistoryDays != cur.HistoryDays || d.SplitSessions != cur.SplitSessions || d.UseCustomStep != cur.UseCustomStep || (d.UseCustomStep && d.CustomStep != cur.CustomStep);
        void Sync()
        {
            var e = TpoSettings.ValidateAggregation(d.BuildValue, d.BuildPeriod, d.ProfileValue, d.ProfilePeriod);
            err.Text = e ?? ""; err.Visibility = e is null ? Visibility.Collapsed : Visibility.Visible;
            var dirty = Dirty();
            apply.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed; apply.IsEnabled = e is null;
            all.Visibility = dirty ? Visibility.Collapsed : Visibility.Visible;
        }
        k = new SettingsKit(p, Sync) { Building = true };
        k.Title("Aggregation", "Changes apply after Apply.");
        k.Row("Build from", k.NumDropdown(() => d.BuildValue, v => d.BuildValue = v, TpoLists.BuildPeriods, () => d.BuildPeriod, v => d.BuildPeriod = v));
        k.Row("Profile aggregation", k.NumDropdown(() => d.ProfileValue, v => d.ProfileValue = v, TpoLists.Periods, () => d.ProfilePeriod, v => d.ProfilePeriod = v));
        k.Row("History", k.Num(() => d.HistoryDays, v => d.HistoryDays = Math.Clamp(v, 1, 400), "days", 96));
        k.Row("Profile per session (ON / RTH)", k.Switch(() => d.SplitSessions, v => d.SplitSessions = v));
        var stepNum = k.Num(() => d.CustomStep, v => d.CustomStep = Math.Clamp(v, 1, 10000), "", 64);
        var stepOn = k.Check("", () => d.UseCustomStep, v => d.UseCustomStep = v); stepOn.Margin = new Thickness(0, 0, 8, 0);
        var stepRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { stepOn, stepNum } };
        k.Row("Custom step (ticks)", stepRow);
        k.OnRefresh(() => { stepNum.IsEnabled = d.UseCustomStep; stepNum.Opacity = d.UseCustomStep ? 1 : 0.45; });
        p.Children.Add(err);
        apply.Click += (_, _) => { if (TpoSettings.ValidateAggregation(d.BuildValue, d.BuildPeriod, d.ProfileValue, d.ProfilePeriod) is null) { vm.ApplyTpoAggregation(d); close(); } };
        all.Click += (_, _) => { close(); allSettings(); };
        buttons.Children.Add(all); buttons.Children.Add(apply);
        p.Children.Add(buttons);
        k.Building = false;
        Sync();
    }

    /// <summary>VOLUME ANALYSIS (§7.1.3, zmiany od razu): profil wolumenu obok liter, pole danych, Value Area, szerokość.</summary>
    private static void BuildVolume(ChartViewModel vm, StackPanel p, Action allSettings)
    {
        var s = vm.Tpo!;
        var k = new SettingsKit(p, () => vm.TpoStyleChanged()) { Building = true };
        k.Title("Volume analysis", "Volume profile next to the letters (ticks up to the replay time).");
        k.SwitchRow("Show volume profile", () => s.VolumeProfile, v => s.VolumeProfile = v);
        k.Row("Data type", k.Dropdown(TpoLists.Fields, () => s.VolumeField, v => s.VolumeField = v, 140));
        k.SwitchRow("Show value area", () => s.VolumeShowValueArea, v => s.VolumeShowValueArea = v);
        k.Row("Width", k.Num(() => s.VolumeWidthPercent, v => s.VolumeWidthPercent = Math.Clamp(v, 5, 100), "%"));
        var all = new Button { Content = "All settings", MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        all.Click += (_, _) => allSettings();
        p.Children.Add(all);
        k.Building = false;
    }

    private static void BuildStyle(ChartViewModel vm, StackPanel p, Action allSettings)
    {
        var s = vm.Tpo!;
        var k = new SettingsKit(p, () => vm.TpoStyleChanged()) { Building = true };
        k.Title("Style", "Changes apply at once.");
        k.Row("Display style", k.Segment(("Boxes", () => s.Display == TpoDisplay.Boxes, () => s.Display = TpoDisplay.Boxes), ("Letters", () => s.Display == TpoDisplay.Letters, () => s.Display = TpoDisplay.Letters)));
        k.Row("Coloring mode", k.Dropdown(TpoLists.Colorings, () => s.Coloring, v => s.Coloring = v, 160));
        k.Row("POC type", k.Dropdown(TpoLists.PocTypes, () => s.Poc, v => s.Poc = v, 160));
        k.Checks([("Initial balance", () => s.ShowIb, v => s.ShowIb = v), ("Midpoint", () => s.ShowMidpoint, v => s.ShowMidpoint = v),
                  ("Show value area", () => s.ShowValueArea, v => s.ShowValueArea = v), ("Fixed Width/Height ratio", () => s.FixedRatio, v => s.FixedRatio = v)], 1);
        var all = new Button { Content = "All settings", MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        all.Click += (_, _) => allSettings();
        p.Children.Add(all);
        k.Building = false;
    }
}

/// <summary>
/// Zawartość okna ustawień panelu TPO (§7.1.5): nawigacja grup po lewej (General, Value Area, POC, Markers, Midpoint, Initial Balance, TPO statistics), SettingsKit po prawej.
/// Zmiany działają od razu; pola wymagające przeliczenia (Value Area %, długość IB) przeliczają profile, reszta tylko przerysowuje.
/// </summary>
public sealed class TpoSettingsView : UserControl
{
    public static readonly string[] Groups = ["General", "Value Area", "POC", "Markers", "Singles", "Midpoint", "Initial Balance", "Volume Analysis", "TPO statistics", "Hotkeys"];
    private readonly ChartViewModel _vm;
    private readonly ContentControl _body = new();
    private readonly Dictionary<string, ChipItem> _nav = [];
    private string _calc = "";

    public TpoSettingsView(ChartViewModel vm, string group = "General")
    {
        _vm = vm;
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 12.5;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nav = new StackPanel { Margin = new Thickness(8, 10, 8, 10) };
        foreach (var g in Groups)
        {
            var name = g; var item = new ChipItem(name, name);
            var b = new Button { Style = (Style)Application.Current.FindResource("SettingsNavButton"), Content = name, DataContext = item, Margin = new Thickness(0, 1, 0, 1) };
            b.Click += (_, _) => ShowGroup(name);
            _nav[name] = item; nav.Children.Add(b);
        }
        grid.Children.Add(new Border { Background = (Brush)Application.Current.FindResource("PanelBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = nav } });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;
        ShowGroup(group);
    }

    private TpoSettings S => _vm.Tpo!;

    public void ShowGroup(string group)
    {
        if (Array.IndexOf(Groups, group) < 0) group = "General";
        foreach (var (k, v) in _nav) v.IsSelected = k == group;
        _calc = S.CalcSignature(_vm.Mode);
        var p = new StackPanel { Margin = new Thickness(20, 16, 20, 16), MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Left };
        var k2 = new SettingsKit(p, Changed) { Building = true };
        switch (group)
        {
            case "Value Area": BuildVa(k2); break;
            case "POC": BuildPoc(k2); break;
            case "Markers": BuildMarkers(k2); break;
            case "Midpoint": BuildMidpoint(k2); break;
            case "Initial Balance": BuildIb(k2); break;
            case "TPO statistics": BuildStats(k2); break;
            case "Singles": BuildSingles(k2); break;
            case "Volume Analysis": BuildVolume(k2); break;
            case "Hotkeys": BuildHotkeys(k2); break;
            default: BuildGeneral(k2); break;
        }
        k2.Building = false;
        _body.Content = p;
    }

    /// <summary>Zmiana pola: przeliczenie, gdy zmienił się podpis obliczeń (VA %, IB), inaczej przerysowanie.</summary>
    private void Changed()
    {
        var sig = S.CalcSignature(_vm.Mode);
        if (sig != _calc) { _calc = sig; _vm.TpoRecalcChanged(); } else _vm.TpoStyleChanged();
    }

    private static TextBlock Cap(string t) => new() { Text = t, Foreground = (Brush)Application.Current.FindResource("MutedBrush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };

    private static StackPanel Inline(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    private static Button Swatch(SettingsKit k, Func<string?> get, Action<string?> set, string key) => k.ColorSwatch(get, set, () => 100, _ => { }, key, showOpacity: false);

    /// <summary>Wiersz „Draw lines”: tryb (None / End of profile / Until intersection / Ray) + styl, grubość i kolor (widoczne, gdy tryb ≠ None).</summary>
    private static void LinesRow(SettingsKit k, string label, TpoLineSettings ls, string defaultKey)
    {
        var style = k.Dropdown(TpoLists.LineStyles, () => ls.Style, v => ls.Style = v, 92); style.Margin = new Thickness(6, 0, 0, 0);
        var width = k.Num(() => ls.Width, v => ls.Width = Math.Clamp(v, 1, 5), "px", 58); width.Margin = new Thickness(6, 0, 0, 0);
        var color = Swatch(k, () => ls.Color, v => ls.Color = v, defaultKey); color.Margin = new Thickness(6, 0, 0, 0);
        k.Row(label, Inline(k.Dropdown(TpoLists.LineModes, () => ls.Mode, v => ls.Mode = v, 140), style, width, color));
        k.OnRefresh(() => { var on = ls.Mode != TpoLines.None ? Visibility.Visible : Visibility.Collapsed; style.Visibility = width.Visibility = color.Visibility = on; });
    }

    private void BuildSingles(SettingsKit k)
    {
        k.Title("Singles", "Single prints: rows with one letter between rows with more letters (one line per run).");
        LinesRow(k, "Draw lines", S.SinglesLine, "TextSoftBrush");
    }

    private void BuildVolume(SettingsKit k)
    {
        var s = S;
        k.Title("Volume Analysis", "Volume profile next to the letters. Data from ticks up to the replay time (aggressor = delta).");
        k.SwitchRow("Show volume profile", () => s.VolumeProfile, v => s.VolumeProfile = v);
        k.Row("Data type", k.Dropdown(TpoLists.Fields, () => s.VolumeField, v => s.VolumeField = v, 140));
        k.SwitchRow("Show value area", () => s.VolumeShowValueArea, v => s.VolumeShowValueArea = v);
        k.Row("Width (of the letters)", k.Num(() => s.VolumeWidthPercent, v => s.VolumeWidthPercent = Math.Clamp(v, 5, 100), "%"));
        LinesRow(k, "POC lines", s.VolumePocLine, "PocBrush");
        LinesRow(k, "Value area lines", s.VolumeVaLine, "VaBrush");
        k.Note("The volume profile uses the row step of the TPO profile. Coloring modes Delta* and Volume* and the statistics Volume, Delta, Trades, VA Volume use the same data.");
    }

    /// <summary>Skróty TPO (bez domyślnych): pole łapie naciśnięty gest (np. Ctrl+Shift+P), Backspace/Delete czyści. Działają, gdy panel TPO ma fokus (po kliknięciu).</summary>
    private void BuildHotkeys(SettingsKit k)
    {
        var s = S;
        k.Title("Hotkeys", "No keys are assigned by default. Click a field and press the keys; Backspace clears. Works when the TPO panel has focus.");
        foreach (var (id, name) in TpoChartView.Commands)
        {
            var cid = id;
            var tb = new TextBox { Style = (Style)Application.Current.FindResource("SettingsNum"), Width = 150, IsReadOnly = true, Text = s.Hotkeys.GetValueOrDefault(cid, "") };
            tb.PreviewKeyDown += (_, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key is Key.Tab) return;
                e.Handled = true;
                if (key is Key.Back or Key.Delete or Key.Escape) { s.Hotkeys.Remove(cid); tb.Text = ""; _vm.TpoStyleChanged(); return; }
                if (TpoChartView.Gesture(key, Keyboard.Modifiers) is not { } g) return;
                foreach (var other in s.Hotkeys.Where(kv => kv.Value == g && kv.Key != cid).Select(kv => kv.Key).ToList()) s.Hotkeys.Remove(other);   // jeden gest = jedno polecenie
                s.Hotkeys[cid] = g; tb.Text = g; _vm.TpoStyleChanged();
            };
            k.Row(name, tb);
        }
    }

    private void BuildGeneral(SettingsKit k)
    {
        var s = S;
        k.Title("General", "TPO Chart: letters (TPO) of every bar per price row, one profile per period.");
        k.Row("Display style", k.Segment(("Boxes", () => s.Display == TpoDisplay.Boxes, () => s.Display = TpoDisplay.Boxes), ("Letters", () => s.Display == TpoDisplay.Letters, () => s.Display = TpoDisplay.Letters)));
        k.Row("Coloring mode", k.Dropdown(TpoLists.Colorings, () => s.Coloring, v => s.Coloring = v, 170));
        var single = k.Row("Profile color", Swatch(k, () => s.SingleColor, v => s.SingleColor = v, "VaBrush"));
        var updown = k.Row("Up / Down / None", Inline(Swatch(k, () => s.UpColor, v => s.UpColor = v, "ImbBuyBrush"), Cap(""), Swatch(k, () => s.DownColor, v => s.DownColor = v, "ImbSellBrush"), Cap(""), Swatch(k, () => s.NoneColor, v => s.NoneColor = v, "TextSoftBrush")));
        var boxText = k.Row("Text color (boxes)", Swatch(k, () => s.BoxTextColor, v => s.BoxTextColor = v, "InsetBrush"));
        k.OnRefresh(() =>
        {
            single.Visibility = s.Coloring == TpoColoring.SingleColor ? Visibility.Visible : Visibility.Collapsed;
            updown.Visibility = s.Coloring is TpoColoring.UpDownBars or TpoColoring.UpDownProfile ? Visibility.Visible : Visibility.Collapsed;
            boxText.Visibility = s.Display == TpoDisplay.Boxes ? Visibility.Visible : Visibility.Collapsed;
        });
        k.SwitchRow("Fixed Width/Height ratio", () => s.FixedRatio, v => s.FixedRatio = v);
        k.SwitchRow("Show bar (OHLC of the profile)", () => s.ShowBar, v => s.ShowBar = v);
        k.SwitchRow("Show profile row count", () => s.ShowRowCount, v => s.ShowRowCount = v);
        k.Row("Cell width", k.Dropdown(TpoSettings.ZoomLevels.Select(z => (z, z + " px")), () => s.CellWidth == 0 ? 8 : s.CellWidth, v => s.CellWidth = v, 100));
        k.Note("Heat map colors the letters by their order in the profile (red = first bars, blue = last). Letters smaller than 7 px are drawn as boxes. Mouse wheel changes the cell width, dragging the price scale zooms prices.");
    }

    private void BuildVa(SettingsKit k)
    {
        var s = S;
        k.Title("Value Area");
        k.SwitchRow("Show value area", () => s.ShowValueArea, v => s.ShowValueArea = v);
        k.Row("Value area", k.Num(() => s.ValueAreaPercent, v => s.ValueAreaPercent = Math.Clamp(v, 1, 100), "%"));
        k.Row("Out of value area", k.Dropdown(TpoLists.OutOfVa, () => s.OutOfVa, v => s.OutOfVa = v, 140));
        var custom = k.Row("Custom colors (text / back)", Inline(Swatch(k, () => s.OutOfVaText, v => s.OutOfVaText = v, "TextBrush"), Cap(""), Swatch(k, () => s.OutOfVaBack, v => s.OutOfVaBack = v, "ControlBrush")));
        k.OnRefresh(() => custom.Visibility = s.OutOfVa == TpoOutOfVa.CustomColor ? Visibility.Visible : Visibility.Collapsed);
        LinesRow(k, "Draw lines (VAH / VAL)", s.VaLine, "VaBrush");
        k.Note("Value area: from the POC row the bigger neighbour row is added (on a tie both) until the share of all letters is reached.");
    }

    private void BuildPoc(SettingsKit k)
    {
        var s = S;
        k.Title("POC");
        k.Row("POC type", k.Dropdown(TpoLists.PocTypes, () => s.Poc, v => s.Poc = v, 160));
        var fin = k.Row("Final POC color", Swatch(k, () => s.PocFinalColor, v => s.PocFinalColor = v, "PocBrush"));
        var mig = k.Row("Migrating POC color", Swatch(k, () => s.PocMigratingColor, v => s.PocMigratingColor = v, "VaPick06Brush"));
        k.OnRefresh(() =>
        {
            fin.Visibility = s.Poc is TpoPoc.Final or TpoPoc.FinalMigrating ? Visibility.Visible : Visibility.Collapsed;
            mig.Visibility = s.Poc is TpoPoc.Migrating or TpoPoc.FinalMigrating ? Visibility.Visible : Visibility.Collapsed;
        });
        LinesRow(k, "Draw lines", s.PocLine, "PocBrush");
        k.Note("Final POC = row with most letters (tie: closest to the midpoint, then the lower price). Migrating POC marks the POC after every bar.");
    }

    private void BuildMarkers(SettingsKit k)
    {
        var s = S;
        k.Title("Markers");
        k.Group("Open markers", () => s.ShowOpen, v => s.ShowOpen = v, () =>
        {
            k.Row("Color", Swatch(k, () => s.OpenColor, v => s.OpenColor = v, "TextBrush"));
            k.Row("Type", k.Dropdown(TpoLists.Markers, () => s.OpenMarker, v => s.OpenMarker = v, 140));
            LinesRow(k, "Draw lines", s.OpenLine, "TextBrush");
        }, open: true);
        k.Group("Close markers", () => s.ShowClose, v => s.ShowClose = v, () =>
        {
            k.Row("Color", Swatch(k, () => s.CloseColor, v => s.CloseColor = v, "TextBrush"));
            k.Row("Type", k.Dropdown(TpoLists.Markers, () => s.CloseMarker, v => s.CloseMarker = v, 140));
            LinesRow(k, "Draw lines", s.CloseLine, "TextBrush");
        }, open: true);
        k.Section("Markers on each bar");
        k.Row("Show", k.Dropdown(TpoLists.EachBar, () => s.EachBar, v => s.EachBar = v, 170));
        k.Row("Type", k.Dropdown(TpoLists.EachBarTypes, () => s.EachBarType, v => s.EachBarType = v, 140));
        k.Row("Open / Close / HL/2", Inline(Swatch(k, () => s.EachOpenColor, v => s.EachOpenColor = v, "TextBrush"), Cap(""), Swatch(k, () => s.EachCloseColor, v => s.EachCloseColor = v, "VaPick07Brush"), Cap(""), Swatch(k, () => s.EachHalfColor, v => s.EachHalfColor = v, "VaPick02Brush")));
    }

    private void BuildMidpoint(SettingsKit k)
    {
        var s = S;
        k.Title("Midpoint");
        k.SwitchRow("Show midpoint", () => s.ShowMidpoint, v => s.ShowMidpoint = v);
        k.Row("Color", Swatch(k, () => s.MidpointColor, v => s.MidpointColor = v, "VaPick09Brush"));
        LinesRow(k, "Draw lines", s.MidpointLine, "VaPick09Brush");
        k.Note("Midpoint = middle of the profile range, rounded to the row step.");
    }

    private void BuildIb(SettingsKit k)
    {
        var s = S;
        k.Title("Initial Balance");
        k.SwitchRow("Show initial balance", () => s.ShowIb, v => s.ShowIb = v);
        k.Row("Style", k.Segment(("Area", () => s.IbStyle == TpoIbStyle.Area, () => s.IbStyle = TpoIbStyle.Area), ("Bar", () => s.IbStyle == TpoIbStyle.Bar, () => s.IbStyle = TpoIbStyle.Bar)));
        var open = k.Row("Open price marker on IB bar", k.Switch(() => s.IbOpenMarker, v => s.IbOpenMarker = v));
        k.OnRefresh(() => open.Visibility = s.IbStyle == TpoIbStyle.Bar ? Visibility.Visible : Visibility.Collapsed);
        k.Row("Period", k.NumDropdown(() => s.IbValue, v => s.IbValue = Math.Clamp(v, 1, 10000), TpoLists.Periods, () => s.IbPeriod, v => s.IbPeriod = v));
        k.Row("Color", Swatch(k, () => s.IbColor, v => s.IbColor = v, "VaPick03Brush"));
        LinesRow(k, "IB High lines", s.IbHighLine, "VaPick03Brush");
        LinesRow(k, "IB Mid lines", s.IbMidLine, "VaPick03Brush");
        LinesRow(k, "IB Low lines", s.IbLowLine, "VaPick03Brush");
        for (var i = 0; i < s.IbExtensions.Count; i++)
        {
            var e = s.IbExtensions[i];
            k.Section($"Initial Balance Extension #{i + 1}");
            k.Row("Value", k.Num(() => e.Value, v => e.Value = Math.Clamp(v, 1, 1000), "%"));
            LinesRow(k, "Draw lines", e.Line, "VaPick03Brush");
        }
        k.Note("Initial balance = bars that start within this time from the first bar of the profile. With profile per session the RTH profile has its own IB from the RTH open. Extensions: IB High + IB range × value and IB Low − IB range × value.");
    }

    private void BuildStats(SettingsKit k)
    {
        var s = S;
        k.Title("TPO statistics", "Table under the profiles. Right-click the table to switch rows.");
        k.SwitchRow("Show TPO statistics", () => s.ShowStats, v => s.ShowStats = v);
        k.Section("Rows");
        k.Checks(TpoChartView.Available.Select(st => (TpoChartView.StatName(st), (Func<bool>)(() => s.StatColumns.Contains(st)), (Action<bool>)(v => { if (v) { if (!s.StatColumns.Contains(st)) s.StatColumns.Add(st); } else s.StatColumns.Remove(st); }))), 2);
    }
}

/// <summary>Okno ustawień panelu TPO (jak „Chart settings”): własna belka, bez ramki systemowej; nieblokujące, jedno na aplikację.</summary>
public sealed class TpoSettingsWindow : Window
{
    private static TpoSettingsWindow? _current;
    private readonly TpoSettingsView _view;
    private readonly ChartViewModel _vm;

    public static TpoSettingsWindow Open(ChartViewModel vm, Window? owner, string group = "General")
    {
        if (_current is { } w && w.IsLoaded && w._vm == vm) { w._view.ShowGroup(group); w.Activate(); return w; }
        _current?.Close();
        _current = new TpoSettingsWindow(vm, group) { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
        return _current;
    }

    public TpoSettingsWindow(ChartViewModel vm, string group = "General")
    {
        _vm = vm;
        Width = 804; Height = 520; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 520; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "TPO Chart settings";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
        bar.Children.Add(new TextBlock { Text = "TPO Chart settings · " + vm.Instrument.UiName, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = (Brush)Application.Current.FindResource("TextSoftBrush") });
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        var close = new Button { Style = (Style)Application.Current.FindResource("CaptionCloseButton"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close" };
        close.Content = new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconClose"), Width = 18, Height = 18 };
        close.Click += (_, _) => Close();
        bar.Children.Add(close);
        Grid.SetRow(bar, 0); root.Children.Add(bar);
        var body = new Border { Child = _view = new TpoSettingsView(vm, group), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(body, 1); root.Children.Add(body);
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }
}
