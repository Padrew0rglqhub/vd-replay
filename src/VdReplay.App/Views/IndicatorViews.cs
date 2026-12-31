using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.App.Theme;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Okienka wskaźników: wybór (przycisk Indicators na pasku wykresu — pole wyszukiwania + lista z <see cref="IndicatorRegistry"/>)
/// i ustawienia jednego wskaźnika (zębatka w wierszu legendy). Treść ustawień per wskaźnik z mapy <see cref="Builders"/>;
/// wskaźnik bez wpisu dostaje sam opis.
/// </summary>
internal static partial class IndicatorViews
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    /// <summary>Powierzchnia okienka jak okienka paska VA; kolor i krój tekstu ustawione jawnie (Popup nie dziedziczy ich z karty wykresu).</summary>
    private static Border Card(UIElement child)
    {
        var b = new Border { Style = Res<Style>("Card"), Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), Child = child };
        b.SetValue(TextElement.ForegroundProperty, Res<Brush>("TextBrush"));
        b.SetValue(TextElement.FontFamilyProperty, Res<FontFamily>("UiFont"));
        b.SetValue(TextElement.FontSizeProperty, 13.0);
        return b;
    }

    // ───────────────────────── okienko wyboru ─────────────────────────

    /// <summary>Okienko wyboru wskaźnika: wpisywanie filtruje listę, klik dodaje do wykresu (dodany = zaznaczony „Added”, klik go nie dubluje).</summary>
    public static Border Picker(ChartViewModel vm, Action? close = null, string query = "")
    {
        var root = new StackPanel { Width = 330, Margin = new Thickness(14, 12, 14, 10) };
        root.Children.Add(new TextBlock { Text = "Indicators", FontSize = 14, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock { Text = "Click to add to this chart.", Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 10) });

        var search = new TextBox { Padding = new Thickness(30, 6, 10, 6), Text = query };
        var hint = new TextBlock { Text = "Search", Foreground = Res<Brush>("MutedBrush"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 0, 1) };
        var box = new Grid();
        box.Children.Add(search);
        box.Children.Add(new Icon { Data = Res<Geometry>("IconSearch"), Width = 15, Height = 15, Foreground = Res<Brush>("MutedBrush"), IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
        box.Children.Add(hint);
        root.Children.Add(box);

        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 420, Content = list });

        void Fill()
        {
            list.Children.Clear();
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var found = IndicatorRegistry.Search(search.Text);
            list.Children.Add(new TextBlock { Text = "BUILT-IN", Style = Res<Style>("SectionLabel"), Margin = new Thickness(8, 4, 0, 4) });
            if (found.Count == 0)
                list.Children.Add(new TextBlock { Text = "No indicators match.", Foreground = Res<Brush>("MutedBrush"), FontSize = 12, Margin = new Thickness(8, 6, 0, 8) });
            foreach (var d in found) list.Children.Add(PickRow(vm, d, Fill));
            CustomSection(list, vm, search.Text, Fill, close);
        }
        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { close?.Invoke(); e.Handled = true; }
            else if (e.Key == Key.Enter && IndicatorRegistry.Search(search.Text) is [var only]) { vm.AddIndicator(only.Id); Fill(); e.Handled = true; }
        };
        Fill();
        var card = Card(root);
        card.Tag = search;   // fokus na pole wyszukiwania po otwarciu
        return card;
    }

    /// <summary>Menu Indicators → Custom: własne wskaźniki (klik = dodaj; nie kompiluje się = otwórz kod) i akcje New / Import / Open folder.</summary>
    private static void CustomSection(StackPanel list, ChartViewModel vm, string query, Action refresh, Action? close)
    {
        var head = new DockPanel { Margin = new Thickness(8, 12, 0, 4) };
        head.Children.Add(new TextBlock { Text = "CUSTOM", Style = Res<Style>("SectionLabel") });
        list.Children.Add(head);
        var cat = CustomHub.Catalog;
        var found = IndicatorRegistry.SearchCustom(query);
        if (cat is null || cat.Entries.Count == 0)
            list.Children.Add(new TextBlock { Text = "No custom indicators yet. Write one in C# or import a .cs file.", Foreground = Res<Brush>("MutedBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 0, 6) });
        else if (found.Count == 0)
            list.Children.Add(new TextBlock { Text = "No custom indicators match.", Foreground = Res<Brush>("MutedBrush"), FontSize = 12, Margin = new Thickness(8, 4, 0, 6) });
        foreach (var d in found)
        {
            var e = cat!.Find(VdReplay.Core.Custom.CustomCatalog.NameOf(d.Id)!);
            if (e is { Ok: false })
            {
                var row = PickRow(vm, d, refresh, "Open code");
                row.MouseLeftButtonUp += (_, _) => { close?.Invoke(); CustomIndicatorUi.Edit(Window.GetWindow(list), e.Name, vm); };
                list.Children.Add(row);
            }
            else list.Children.Add(PickRow(vm, d, refresh));
        }
        var acts = new WrapPanel { Margin = new Thickness(4, 6, 0, 2) };
        Button A(string text, Action click)
        {
            var b = new Button { Content = text, MinHeight = 26, Padding = new Thickness(10, 2, 10, 2), FontSize = 12, Margin = new Thickness(4, 0, 4, 4), Tag = text };
            b.Click += (_, _) => { var w = Window.GetWindow(list); close?.Invoke(); click(); _ = w; };
            return b;
        }
        acts.Children.Add(A("New indicator", () => CustomIndicatorUi.New(Application.Current.MainWindow, vm)));
        acts.Children.Add(A("Import .cs…", () => CustomIndicatorUi.Import(Application.Current.MainWindow, vm)));
        acts.Children.Add(A("Open folder", CustomIndicatorUi.OpenFolder));
        list.Children.Add(acts);
    }

    private static Border PickRow(ChartViewModel vm, IndicatorDef d, Action refresh, string? badText = null)
    {
        var added = vm.Indicators.IsAdded(d.Id);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock { Text = d.Name, Foreground = Res<Brush>(added ? "TextBrush" : "TextSoftBrush"), FontSize = 13 });
        if (d.Ai) nameRow.Children.Add(new Border { Background = Res<Brush>("AccentBrush"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(6, 2, 0, 1), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "AI", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Res<Brush>("OnAccentBrush") } });
        text.Children.Add(nameRow);
        text.Children.Add(new TextBlock { Text = d.Description, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        g.Children.Add(text);
        FrameworkElement mark = badText is not null
            ? new TextBlock { Text = badText, Foreground = Res<Brush>("DangerBrush"), FontSize = 11.5, FontWeight = FontWeights.SemiBold }
            : added
            ? new TextBlock { Text = "Added", Foreground = Res<Brush>("AccentBrush"), FontSize = 11.5, FontWeight = FontWeights.SemiBold }
            : new Icon { Data = Res<Geometry>("IconPlus"), Width = 16, Height = 16, Foreground = Res<Brush>("MutedBrush") };
        mark.VerticalAlignment = VerticalAlignment.Center; mark.Margin = new Thickness(12, 0, 2, 0);
        Grid.SetColumn(mark, 1);
        g.Children.Add(mark);
        var row = new Border { Child = g, Padding = new Thickness(8, 6, 8, 7), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = added ? Cursors.Arrow : Cursors.Hand, Tag = d.Id };
        row.MouseEnter += (_, _) => row.Background = Res<Brush>("HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        if (badText is null) row.MouseLeftButtonUp += (_, _) => { if (vm.Indicators.IsAdded(d.Id)) return; vm.AddIndicator(d.Id); refresh(); };
        return row;
    }

    // ───────────────────────── ustawienia jednego wskaźnika ─────────────────────────

    /// <summary>Treść okienka zębatka per wskaźnik (id z rejestru). Zmiany od razu na wykresie (<see cref="ChartViewModel.IndicatorsChanged"/>).</summary>
    private static readonly Dictionary<string, Action<SettingsKit, IndicatorSettings>> Builders = new()
    {
        [IndicatorRegistry.Volume] = (k, s) => k.Note("Hidden while footprint cells are shown."),
        [IndicatorRegistry.Delta] = (k, s) => k.Note("How far back Delta and Cumulative delta are calculated: View → History."),
        [IndicatorRegistry.Cvd] = (k, s) =>
        {
            k.Row("Reset", k.Dropdown(new[] { (CvdReset.TradingDay, "Trading day (18:00 NY)"), (CvdReset.RthOpen, "RTH open"), (CvdReset.None, "None") }, () => s.Reset, v => s.Reset = v, 170));
            k.SwitchRow("Moving average", () => s.CvdMa, v => s.CvdMa = v);
            var per = k.Row("MA period", k.Num(() => s.CvdMaPeriod, v => s.CvdMaPeriod = v, "bars"));
            k.OnRefresh(() => per.IsEnabled = s.CvdMa);
            k.Note("History (how far back): View → History.");
        },
        [IndicatorRegistry.Heatmap] = HeatmapSettingsView,
        [IndicatorRegistry.ProfileLevels] = LevelsSettings,
        [IndicatorRegistry.FlowMap] = FlowSettings,
    };

    /// <summary>zębatka heatmapy księgi: skala (auto percentyl / ręczna), krycie, bid+ask razem albo osobno, ukrywanie małych zleceń, folder danych.</summary>
    private static void HeatmapSettingsView(SettingsKit k, IndicatorSettings s)
    {
        var h = s.Heat;
        k.Section("Color scale");
        k.Row("Threshold", k.Dropdown(new[] { (VdReplay.Core.Depth.HeatScale.Auto, "Auto (percentile)"), (VdReplay.Core.Depth.HeatScale.Manual, "Manual (contracts)") }, () => h.Scale, v => h.Scale = v, 170));
        var pct = k.Row("Full color at", k.Dec(() => h.Percentile, v => h.Percentile = Math.Clamp(v, 50, 99.9), "percentile", 0, "0.#"));
        var man = k.Row("Full color at", k.Num(() => h.ManualMax, v => h.ManualMax = Math.Clamp(v, 1, 100_000), "contracts"));
        k.OnRefresh(() => { pct.Visibility = h.Scale == VdReplay.Core.Depth.HeatScale.Auto ? Visibility.Visible : Visibility.Collapsed; man.Visibility = h.Scale == VdReplay.Core.Depth.HeatScale.Manual ? Visibility.Visible : Visibility.Collapsed; });
        k.Row("Opacity", k.Num(() => h.Opacity, v => h.Opacity = Math.Clamp(v, 5, 100), "%"));
        k.Row("Hide orders below", k.Num(() => h.MinSize, v => h.MinSize = Math.Clamp(v, 0, 100_000), "contracts"));
        k.Row("Bid and ask", k.Dropdown(new[] { (VdReplay.Core.Depth.HeatSides.Combined, "One scale"), (VdReplay.Core.Depth.HeatSides.Separate, "Separate colors") }, () => h.Sides, v => h.Sides = v, 170));
        k.Note("Each cell = average resting size at that price during the cell's time (book snapshots; gaps in the recording stay empty). Only up to the replay time. Colors: section Colors below (Default = theme color).");
        k.Section("Data");
        k.Row("Depth data folder", k.TextField(() => DepthHub.UserRoot ?? "", v => DepthHub.SetUserRoot(v), 170, 260));
        k.Note("Files <folder>/<SYMBOL>/YYYY-MM-DD.parquet (one UTC day each), read in place — nothing is copied. Also searched: <data>/depth and <archive>/ksiega. Format: docs/DEPTH-FORMAT.md.");
    }

    /// <summary>zębatka własnego wskaźnika: parametry z [InputParameter] (liczba / przełącznik / lista / tekst), kolory linii, „Edit code”.</summary>
    private static void CustomSettings(SettingsKit k, StackPanel p, ChartViewModel vm, CustomIndicatorState st)
    {
        var e = CustomHub.Catalog?.Find(st.Name);
        if (e is not { Ok: true })
        {
            k.Add(new TextBlock { Text = e is null ? "The file is missing from the indicators folder." : "Does not compile: " + e.Result.Errors.FirstOrDefault(), Foreground = Res<Brush>("DangerBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) });
        }
        else
        {
            var info = e.Result.Info!;
            if (info.Inputs.Count > 0) k.Section("Settings");
            foreach (var inp in info.Inputs)
            {
                string Get() => st.Inputs.TryGetValue(inp.Member, out var v) ? v : inp.Default;
                void Set(string v) { if (v == inp.Default) st.Inputs.Remove(inp.Member); else st.Inputs[inp.Member] = v; }
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                double Dbl() => double.TryParse(Get(), System.Globalization.NumberStyles.Float, ci, out var d) ? d : 0;
                var label = inp.Label.Length > 34 ? inp.Label[..34] + "…" : inp.Label;
                if (inp.Variants.Count > 0)
                    k.Row(label, k.Dropdown(inp.Variants.Select(v => (v.Value, v.Label)), Get, Set, 150));
                else if (inp.Type == "bool") k.SwitchRow(label, () => Get() == "true", v => Set(v ? "true" : "false"));
                else if (inp.Type == "enum") k.Row(label, k.Dropdown(inp.EnumValues.Select(v => (v, v)), Get, Set, 150));
                else if (inp.Type == "int") k.Row(label, k.Num(() => (int)Dbl(), v => Set(Math.Clamp(v, Math.Max(int.MinValue, inp.Min), Math.Min(int.MaxValue, inp.Max)).ToString(ci))));
                else if (inp.Type == "double") k.Row(label, k.Dec(Dbl, v => Set(Math.Clamp(v, inp.Min, Math.Max(inp.Min, inp.Max)).ToString("R", ci))));
                else k.Row(label, k.TextField(Get, Set, 150, 200));
            }
            if (info.Lines.Count > 0) k.Section("Lines");
            for (var i = 0; i < info.Lines.Count; i++)
            {
                var li = i; var line = info.Lines[i];
                while (st.Colors.Count <= li) st.Colors.Add(null);
                var key = line.Color.Key is { } ck && ck != "Transparent" ? ck + "Brush" : "VaBrush";
                k.Row(line.Name, k.ColorSwatch(() => st.Colors[li], v => st.Colors[li] = v, () => 100, _ => { }, key, false));
            }
        }
        var acts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        acts.Children.Add(k.ActionButton("Edit code", () => CustomIndicatorUi.Edit(Window.GetWindow(p), st.Name, vm)));
        k.Add(acts);
        if (e?.Ai == true) k.Note("Written by AI through MCP.");
    }

    /// <summary>Zakładka „Inputs” okna ustawień wskaźnika: parametry i kolory (pusty kolor = kolor z motywu).</summary>
    internal static void BuildInputs(SettingsKit k, StackPanel p, ChartViewModel vm, string id)
    {
        var d = IndicatorRegistry.Find(id);
        if (d is not null) p.Children.Add(new TextBlock { Text = d.Description, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        if (Builders.TryGetValue(id, out var b)) b(k, vm.Indicators);
        else if (vm.Indicators.CustomState(id) is { } st) CustomSettings(k, p, vm, st);
        var slots = IndicatorLook.ColorSlots(id);
        if (slots.Count == 0) return;
        k.Section("Colors");
        var ind = vm.Indicators;
        foreach (var sl in slots)
            k.Row(sl.Label, k.ColorSwatch(() => ind.ColorOf(sl.Key), v => ind.SetColor(sl.Key, v), () => 100, _ => { }, sl.DefaultBrush, showOpacity: false));
    }

    /// <summary>Zakładka „Visibility”: na jakich interwałach wskaźnik się rysuje (przełącznik i zakres od–do dla minut, godzin i dni).</summary>
    internal static void BuildVisibility(SettingsKit k, ChartViewModel vm, string id)
    {
        var v = vm.Indicators.VisibilityOf(id);
        void Line(string label, string unit, int max, Func<bool> on, Action<bool> setOn, Func<int> from, Action<int> setFrom, Func<int> to, Action<int> setTo)
        {
            var sw = k.Switch(on, x => { setOn(x); v.Normalize(); });
            var f = k.Num(from, x => { setFrom(Math.Clamp(x, 1, max)); v.Normalize(); }, "", 64);
            var t = k.Num(to, x => { setTo(Math.Clamp(x, 1, max)); v.Normalize(); }, unit, 64);
            var dash = new TextBlock { Text = "–", Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { f, dash, t } };
            row.Margin = new Thickness(12, 0, 0, 0);
            k.Row(label, new StackPanel { Orientation = Orientation.Horizontal, Children = { sw, row } });
            k.OnRefresh(() => row.IsEnabled = on());
        }
        Line("Minutes", "m", IntervalVisibility.MaxMinutes, () => v.Minutes, x => v.Minutes = x, () => v.MinutesFrom, x => v.MinutesFrom = x, () => v.MinutesTo, x => v.MinutesTo = x);
        Line("Hours", "h", IntervalVisibility.MaxHours, () => v.Hours, x => v.Hours = x, () => v.HoursFrom, x => v.HoursFrom = x, () => v.HoursTo, x => v.HoursTo = x);
        Line("Days", "D", IntervalVisibility.MaxDays, () => v.Days, x => v.Days = x, () => v.DaysFrom, x => v.DaysFrom = x, () => v.DaysTo, x => v.DaysTo = x);
        k.Note("The indicator is drawn only on chart intervals inside these ranges (e.g. Minutes 1–15 = on 1m, 5m and 15m). Outside them its pane disappears and its legend row is greyed.");
    }

    /// <summary>Treść okna ustawień jednego wskaźnika w ramce (zrzuty ekranu).</summary>
    public static Border Settings(ChartViewModel vm, string id) => Card(new IndicatorSettingsView(vm, id, null) { Width = 420, Height = 460 });
}
