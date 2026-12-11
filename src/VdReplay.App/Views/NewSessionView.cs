using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.App.Theme;
using VdReplay.App.Views.Dashboard;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.App.Views;

/// <summary>
/// Okno Nowa sesja (nakładka na oknie głównym, jak inne dialogi) wg makiety nowa-sesja-v1: nagłówek z zakładkami Backtesting / Prop firm
/// i presetami, z lewej strony Basics / More options / Prop rules, na dole Cancel i Create session. Budowane w kodzie od nowa po każdej akcji
/// (<see cref="NewSessionDialog.Changed"/>); pola tekstowe piszą do modelu bez przebudowy. Kolory tylko z motywu.
/// </summary>
internal sealed class NewSessionView : UserControl
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private NewSessionDialog? _vm;
    private readonly Border _card = new() { Width = 900, Height = 880, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _error;

    public NewSessionView()
    {
        _card.Style = Kit.Res<Style>("Card");
        _card.BorderBrush = Ink.LineStrong;
        _card.Padding = new Thickness(0);
        var root = new Grid();
        root.Children.Add(new Border { Background = Ink.B("BackBrush"), Opacity = 0.72 });
        root.Children.Add(_card);
        root.SizeChanged += (_, e) => _card.MaxHeight = Math.Max(420, e.NewSize.Height - 40);   // stała wysokość jak w makiecie, mniejsza w niskim oknie
        Content = root;
        FontFamily = Kit.Res<FontFamily>("UiFont");
        Foreground = Ink.Text;
        DataContextChanged += (_, _) => Attach(DataContext as NewSessionDialog);
        // Get more data… → po pobraniu / imporcie zakresy instrumentów od nowa
        void OnData() => _vm?.RefreshData();
        Loaded += (_, _) => DataHub.Changed += OnData;
        Unloaded += (_, _) => DataHub.Changed -= OnData;
        PreviewKeyDown += OnKey;
    }

    internal NewSessionDialog? Vm => _vm;

    private void Attach(NewSessionDialog? vm)
    {
        if (_vm is not null) { _vm.Changed -= Build; _vm.PropertyChanged -= OnVmProp; }
        _vm = vm;
        if (vm is null) { _card.Child = null; return; }
        vm.Changed += Build;
        vm.PropertyChanged += OnVmProp;
        Build();
    }

    private void OnVmProp(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DialogBase.Error) && _error is not null && _vm is not null)
        { _error.Text = _vm.Error; _error.Visibility = _vm.HasError ? Visibility.Visible : Visibility.Collapsed; }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Escape) { _vm.CancelCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Return && Keyboard.FocusedElement is not Button) { Keyboard.ClearFocus(); _ = _vm.CreateAsync(); e.Handled = true; }
    }

    // ───────────────────────── całość ─────────────────────────
    private void Build()
    {
        if (_vm is not { } vm) return;
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.Children.Add(Header(vm));

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nav = new StackPanel { Margin = new Thickness(10, 14, 10, 14) };
        nav.Children.Add(NavItem("Basics", "Name, balance, instrument, dates & layout", 0));
        nav.Children.Add(NavItem("More options", "Commission, slippage, contract limits, replay settings", 1));
        nav.Children.Add(NavItem("Prop rules", vm.IsProp ? "Challenge rules and your templates" : "Only in Prop firm mode — templates", 2, vm.IsProp));
        body.Children.Add(new Border { BorderBrush = Ink.Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = nav });
        var page = new StackPanel { Margin = new Thickness(24, 18, 24, 20) };
        if (vm.Page == 0) Basics(vm, page); else if (vm.Page == 1) More(vm, page); else PropPage(vm, page);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page };
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);
        var bodyBox = new Border { BorderBrush = Ink.Line, BorderThickness = new Thickness(0, 1, 0, 1), Child = body };
        Grid.SetRow(bodyBox, 1);
        g.Children.Add(bodyBox);
        var foot = Footer(vm);
        Grid.SetRow(foot, 2);
        g.Children.Add(foot);
        _card.Child = g;
    }

    private Grid Header(NewSessionDialog vm)
    {
        var h = Kit.Cols(0, 0, 1, 0, 0);
        h.Margin = new Thickness(22, 16, 14, 16);
        h.Children.Add(Kit.At(new TextBlock { Text = "New session", FontSize = 19, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) }, 0));
        h.Children.Add(Kit.At(Tabs(["Backtesting", "Prop firm"], vm.IsProp ? 1 : 0, i => vm.SetKind(i == 1 ? SessionKind.PropFirm : SessionKind.Backtesting), 32), 1));
        var presets = vm.Presets;
        var pb = DropButton(vm.PresetName is { } pn ? "Preset: " + pn : presets.Count == 0 ? "Presets: none yet" : $"Presets ({presets.Count})", 200, menu =>
        {
            foreach (var p in presets) menu.Items.Add(Item("Load: " + p.Name, () => vm.LoadPreset(p.Name)));
            if (presets.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(Item("Save current settings as preset…", () => AskPresetName(vm)));
            foreach (var p in presets) menu.Items.Add(Item("Delete: " + p.Name, () => vm.DeletePreset(p.Name)));
        });
        pb.ToolTip = "Presets keep everything except the name and dates";
        h.Children.Add(Kit.At(pb, 3));
        var close = new Button { Style = Kit.Res<Style>("GhostButton"), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Close (Esc)", Content = Kit.Icon("IconClose", 16) };
        close.Click += (_, _) => vm.CancelCommand.Execute(null);
        h.Children.Add(Kit.At(close, 4));
        return h;
    }

    private Grid Footer(NewSessionDialog vm)
    {
        var f = Kit.Cols(1, 0, 0);
        f.Margin = new Thickness(22, 12, 22, 14);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _error = new TextBlock { Text = vm.Error, Foreground = Ink.B("DangerBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = vm.HasError ? Visibility.Visible : Visibility.Collapsed };
        left.Children.Add(_error);
        if (vm.Info.Length > 0 && !vm.HasError) left.Children.Add(Kit.Small(vm.Info, Ink.Soft, 12));
        f.Children.Add(Kit.At(left, 0));
        var cancel = new Button { Style = Kit.Res<Style>("GhostButton"), Width = double.NaN, Height = 38, Padding = new Thickness(16, 0, 16, 0), Content = new TextBlock { Text = "Cancel", FontSize = 13 } };
        cancel.Click += (_, _) => vm.CancelCommand.Execute(null);
        f.Children.Add(Kit.At(cancel, 1));
        var create = new Button { Style = Kit.Res<Style>("PrimaryButton"), Height = 38, MinWidth = 134, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(18, 0, 18, 0), Content = new TextBlock { Text = "Create session", FontSize = 13, FontWeight = FontWeights.SemiBold } };
        create.Click += (_, _) => _ = vm.CreateAsync();
        f.Children.Add(Kit.At(create, 2));
        return f;
    }

    private Button NavItem(string title, string sub, int page, bool enabled = true)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = enabled ? Ink.Text : Ink.Muted });
        sp.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = Ink.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        var sel = _vm!.Page == page;
        var b = new Button
        {
            Style = Kit.Res<Style>("FieldButton"), HorizontalAlignment = HorizontalAlignment.Stretch, BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 9, 12, 10), Margin = new Thickness(0, 0, 0, 6), Content = sp, IsEnabled = enabled,
            Background = sel ? Ink.B("ControlBrush") : Brushes.Transparent,
        };
        b.Click += (_, _) => _vm.SetPage(page);
        return b;
    }

    // ───────────────────────── Basics ─────────────────────────
    private void Basics(NewSessionDialog vm, StackPanel p)
    {
        Label(p, "Session name", true, first: true);
        p.Children.Add(Field(vm.Name, s => vm.Name = s, "e.g. IB breakout #13"));

        Label(p, "Account balance", true);
        var bal = new WrapPanel();
        for (var i = 0; i < NewSessionDialog.BalanceChoices.Length; i++)
        {
            var k = i;
            bal.Children.Add(Choice("$" + (NewSessionDialog.BalanceChoices[i] / 1000).ToString("0", Inv) + "K", vm.BalanceIndex == i, () => vm.SetBalance(k)));
        }
        bal.Children.Add(Choice("Custom", vm.BalanceIndex < 0, () => vm.SetBalance(-1)));
        if (vm.BalanceIndex < 0)
        {
            var c = Field(vm.CustomBalanceText, s => vm.CustomBalanceText = s, "e.g. 25000");
            c.Width = 140; c.Margin = new Thickness(4, 0, 0, 0); c.VerticalAlignment = VerticalAlignment.Center;
            bal.Children.Add(c);
        }
        p.Children.Add(Box(bal, new Thickness(12, 12, 12, 8)));

        Label(p, "Tags");
        p.Children.Add(Field(vm.TagsText, s => vm.TagsText = s, "e.g. IB breakout, London, A+ setups — separated by commas"));

        var instHead = Label(p, "Instrument", true);
        var more = new Button { Style = Kit.Res<Style>("ChipButton"), Content = "Get more data…", Margin = new Thickness(10, 0, 0, 0), ToolTip = "Get data: Dukascopy or your own file" };
        more.Click += (_, _) => vm.GetData();
        instHead.Children.Add(more);
        p.Children.Add(InstrumentPicker(vm));

        Label(p, "Session period", true);
        p.Children.Add(Box(Period(vm), new Thickness(14, 12, 14, 14)));

        var two = Kit.Cols(1, -14, 1);
        var wsCol = new StackPanel();
        Label(wsCol, "Workspace (layout)");
        wsCol.Children.Add(vm.Workspaces.Count == 0
            ? Static("Current layout")
            : Pick(vm.Workspace ?? "Current layout", vm.Workspaces.Select(w => (w, (Action)(() => vm.SetWorkspace(w))))));
        two.Children.Add(Kit.At(wsCol, 0));
        var sfCol = new StackPanel();
        Label(sfCol, "Start from");
        sfCol.Children.Add(Pick(vm.StartFromText(vm.StartFrom), Enum.GetValues<StartFrom>().Select(f => (vm.StartFromText(f), (Action)(() => vm.SetStartFrom(f))))));
        if (vm.StartFrom == StartFrom.Exact)
        {
            var t = Field(vm.ExactTimeText, s => vm.ExactTimeText = s, "HH:mm");
            t.Margin = new Thickness(0, 6, 0, 0); t.ToolTip = "New York time; 18:00 and later = the evening before the picked day";
            sfCol.Children.Add(t);
        }
        two.Children.Add(Kit.At(sfCol, 2));
        p.Children.Add(two);

        Label(p, "Hide future news & dates");
        var blind = Kit.Cols(1, 0);
        var bt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bt.Children.Add(new TextBlock { Text = "Blind mode: hide dates until the session ends", FontSize = 13 });
        bt.Children.Add(Kit.Small("Chart axis, replay header, News and panels show only the weekday and time. The dashboard reveals the dates when the session ends.", Ink.Muted, 11.5));
        ((TextBlock)bt.Children[1]).TextWrapping = TextWrapping.Wrap;
        blind.Children.Add(Kit.At(bt, 0));
        var sw = new CheckBox { Style = Kit.Res<Style>("SettingsSwitch"), IsChecked = vm.Blind, Margin = new Thickness(12, 0, 0, 0) };
        sw.Click += (_, _) => vm.SetBlind(sw.IsChecked == true);
        blind.Children.Add(Kit.At(sw, 1));
        p.Children.Add(Box(blind, new Thickness(14, 10, 14, 10)));
    }

    private FrameworkElement InstrumentPicker(NewSessionDialog vm)
    {
        var face = new StackPanel { Orientation = Orientation.Horizontal };
        face.Children.Add(SymbolBadge(vm.Symbol));
        face.Children.Add(new TextBlock { Text = vm.RangeText(vm.Symbol), Foreground = Ink.Soft, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
        return DropButton(face, double.NaN, menu =>
        {
            foreach (var i in Instrument.All)
            {
                var s = i.UiName;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = s, FontWeight = FontWeights.SemiBold, Width = 70 });
                row.Children.Add(new TextBlock { Text = vm.RangeText(s), Foreground = Ink.Muted });
                var it = new MenuItem { Header = row };
                it.Click += (_, _) => vm.SelectSymbol(s);
                menu.Items.Add(it);
            }
        }, height: 40);
    }

    private static Border SymbolBadge(string s) => new()
    {
        Background = Ink.Alpha("AccentColor", 0.16), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = s, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ink.Profit },
    };

    private StackPanel Period(NewSessionDialog vm)
    {
        var sp = new StackPanel();
        var row = Kit.Cols(1, -14, 1);
        var a = new StackPanel();
        a.Children.Add(Kit.Small("Start", Ink.Soft, 12));
        a.Children.Add(CalendarButton(vm.StartText, vm.Calendar, "Pick the start day (days with data only)"));
        row.Children.Add(Kit.At(a, 0));
        var b = new StackPanel();
        b.Children.Add(Kit.Small("End", Ink.Soft, 12));
        b.Children.Add(vm.EndCustom ? CalendarButton(vm.EndText, vm.EndCalendar, "Last trading day of the session (ends 17:00 NY)") : Static("Automatic", muted: true));
        row.Children.Add(Kit.At(b, 2));
        sp.Children.Add(row);

        var avail = vm.AvailableDays;
        var hint = new TextBlock { FontSize = 11.5, Foreground = Ink.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        hint.Inlines.Add(vm.EndCustom ? "The session stops at the end day and then reveals its dates. " : "The session extends on its own while you replay. ");
        hint.Inlines.Add(avail.Count == 0 ? "No data for this instrument yet. " : $"Available: {avail.Min:yyyy-MM-dd} → {avail.Max:yyyy-MM-dd}. ");
        sp.Children.Add(hint);
        var rnd = new Button { Style = Kit.Res<Style>("ChipButton"), Foreground = Ink.Profit, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 4, 0, 0), Height = 24, ToolTip = "A random day from the available range (not the last days); turns blind mode on" };
        var rs = new StackPanel { Orientation = Orientation.Horizontal };
        rs.Children.Add(Kit.Icon("IconDice", 14, Ink.Profit));
        rs.Children.Add(new TextBlock { Text = vm.RandomPicked ? "Random start date — pick again" : "Random start date", Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        rnd.Content = rs;
        rnd.Click += (_, _) => vm.RandomStart();
        var rr = new StackPanel { Orientation = Orientation.Horizontal };
        rr.Children.Add(rnd);
        rr.Children.Add(Kit.Small("(blind test — you don't know the date until the end)", Ink.Muted, 11.5));
        ((TextBlock)rr.Children[1]).VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(rr);
        var seg = Tabs(["Automatic", "Custom"], vm.EndCustom ? 1 : 0, i => vm.SetEndCustom(i == 1), 30);
        seg.HorizontalAlignment = HorizontalAlignment.Left; seg.Margin = new Thickness(0, 10, 0, 0);
        sp.Children.Add(seg);
        return sp;
    }

    /// <summary>Pole daty: tekst + ikona kalendarza; klik otwiera kalendarz (dni z danymi), wybór dnia zamyka.</summary>
    private Button CalendarButton(string text, CalendarModel cal, string tip)
    {
        var face = Kit.Cols(1, 0);
        face.Children.Add(Kit.At(new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, 0));
        face.Children.Add(Kit.At(Kit.Icon("IconCalendar", 16, Ink.Soft), 1));
        var b = FieldButton(face, 40);
        b.ToolTip = tip;
        var pop = new Popup { PlacementTarget = b, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
        pop.Child = new Border { Width = 300, Background = Ink.B("PanelBrush"), Child = new ContentControl { Content = cal, Focusable = false } };
        void Close() => pop.IsOpen = false;
        pop.Opened += (_, _) => cal.SelectionChanged += Close;
        pop.Closed += (_, _) => cal.SelectionChanged -= Close;
        b.Click += (_, _) => pop.IsOpen = true;
        return b;
    }

    // ───────────────────────── More options ─────────────────────────
    private void More(NewSessionDialog vm, StackPanel p)
    {
        Label(p, "Commission per contract and side ($)", first: true);
        p.Children.Add(Field(vm.CommissionText, s => vm.CommissionText = s, "empty = the instrument's default"));
        Note(p, "Saved with this session's SIM account (Trade panel → Commission shows the same number).");

        Label(p, "Slippage (ticks)");
        p.Children.Add(Field(vm.SlippageText, s => vm.SlippageText = s, "0"));
        Note(p, "Market and stop entries, stop-loss and manual closes fill this many ticks worse. Limit orders and take-profit fill at their price.");

        Label(p, "Max contracts per order");
        p.Children.Add(Field(vm.MaxContractsText, s => vm.MaxContractsText = s, "10"));
        Note(p, "Shortcut to Trade panel settings → max contracts (an app-wide setting, not only this session).");

        Label(p, "Skip time outside RTH while playing");
        var row = Kit.Cols(1, 0);
        row.Children.Add(Kit.At(new TextBlock { Text = "RTH skip", FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, 0));
        var sw = new CheckBox { Style = Kit.Res<Style>("SettingsSwitch"), IsChecked = vm.RthSkip };
        sw.Click += (_, _) => vm.SetRthSkip(sw.IsChecked == true);
        row.Children.Add(Kit.At(sw, 1));
        p.Children.Add(Box(row, new Thickness(14, 10, 14, 10)));
        Note(p, "Shortcut to the replay bar's RTH skip (app-wide).");
    }

    // ───────────────────────── Prop rules ─────────────────────────
    private void PropPage(NewSessionDialog vm, StackPanel p)
    {
        var r = vm.Prop;
        Label(p, "Template", first: true);
        var names = vm.Templates?.All.Select(t => t.Name).ToList() ?? [];
        p.Children.Add(names.Count == 0
            ? Static("No templates yet — save one in Trade panel settings → Prop mode", muted: true)
            : Pick(vm.TemplateName ?? "Load a template…", names.Select(n => (n, (Action)(() => vm.LoadTemplate(n))))));
        Note(p, "Empty field = no limit. Account size = the account balance from Basics.");

        var g = Kit.Cols(1, -14, 1);
        Kit.Rows(g, 5);
        void Cell(int i, string label, UIElement field)
        {
            var sp = new StackPanel();
            Label(sp, label);
            sp.Children.Add(field);
            g.Children.Add(Kit.At(sp, i % 2 == 0 ? 0 : 2, i / 2));
        }
        Cell(0, "Profit target ($)", Opt(() => r.ProfitTarget, v => r.ProfitTarget = v));
        Cell(1, "Max loss ($)", Opt(() => r.MaxLoss, v => r.MaxLoss = v));
        Cell(2, "Daily loss limit ($)", Opt(() => r.DailyLossLimit, v => r.DailyLossLimit = v));
        Cell(3, "Trailing stops at balance ($)", Opt(() => r.TrailingStopsAt, v => r.TrailingStopsAt = v));
        Cell(4, "Consistency: best day at most (% of profit)", Opt(() => r.ConsistencyPercent, v => r.ConsistencyPercent = v));
        Cell(5, "Minimum trading days", OptInt(() => r.MinTradingDays, v => r.MinTradingDays = v is { } d ? (int)Math.Round(d) : null));
        Cell(6, "Max mini contracts", OptInt(() => r.MaxMini, v => r.MaxMini = v is { } d ? (int)Math.Round(d) : null));
        Cell(7, "Max micro contracts", OptInt(() => r.MaxMicro, v => r.MaxMicro = v is { } d ? (int)Math.Round(d) : null));
        p.Children.Add(g);

        Label(p, "Drawdown");
        var kinds = new[] { DrawdownKind.Static, DrawdownKind.IntradayTrailing, DrawdownKind.EodTrailing };
        var dd = Tabs(["Static", "Intraday trailing", "EOD trailing"], Array.IndexOf(kinds, r.Drawdown), i => { r.Drawdown = kinds[i]; Rebuild(); }, 30);
        dd.HorizontalAlignment = HorizontalAlignment.Left;
        p.Children.Add(dd);

        Label(p, "Positions");
        var row = Kit.Cols(1, 0);
        row.Children.Add(Kit.At(new TextBlock { Text = "Close positions at the end of the trading day (17:00 NY)", FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, 0));
        var sw = new CheckBox { Style = Kit.Res<Style>("SettingsSwitch"), IsChecked = r.NoOvernight };
        sw.Click += (_, _) => r.NoOvernight = sw.IsChecked == true;
        row.Children.Add(Kit.At(sw, 1));
        p.Children.Add(Box(row, new Thickness(14, 10, 14, 10)));
        Note(p, r.HasHours ? $"Trading hours from the template: {r.HoursFrom:HH\\:mm}–{r.HoursTo:HH\\:mm} NY." : "Trading hours and the floor line: Trade panel settings → Prop mode, once the session is open.");
    }

    private void Rebuild() => Build();

    /// <summary>Pole liczby opcjonalnej (puste = bez limitu): zatwierdza przy zmianie tekstu, zła wartość zostaje poprzednia.</summary>
    private static Grid Opt(Func<double?> get, Action<double?> set)
    {
        var tb = Field(get() is { } v ? v.ToString("0.##", Inv) : "", s =>
        {
            var t = s.Trim().Replace(" ", "").Replace(",", "");
            if (t.Length == 0) set(null);
            else if (double.TryParse(t, NumberStyles.Float, Inv, out var x) && double.IsFinite(x) && x >= 0) set(x);
        }, "no limit");
        return tb;
    }

    private static Grid OptInt(Func<int?> get, Action<double?> set) => Opt(() => get() is { } v ? (double?)v : null, set);

    // ───────────────────────── klocki ─────────────────────────
    private static StackPanel Label(Panel p, string text, bool required = false, bool first = false)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, first ? 0 : 16, 0, 7) };
        sp.Children.Add(new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (required) sp.Children.Add(new TextBlock { Text = " *", FontSize = 13, Foreground = Ink.B("DangerBrush"), VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(sp);
        return sp;
    }

    private static void Note(Panel p, string text) =>
        p.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = Ink.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });

    /// <summary>Pole tekstowe z podpowiedzią (placeholder, gdy puste); każda zmiana tekstu idzie do modelu.</summary>
    private static Grid Field(string text, Action<string> set, string placeholder)
    {
        var tb = new TextBox { Text = text, Height = 38, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 10, 0), FontSize = 13 };
        var hint = new TextBlock { Text = placeholder, FontSize = 13, Foreground = Ink.Muted, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13, 0, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        void Paint() => hint.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Paint();
        tb.TextChanged += (_, _) => { set(tb.Text); Paint(); };
        return new Grid { Children = { tb, hint } };
    }

    private static Border Box(UIElement child, Thickness pad) => new()
    {
        Background = Ink.B("InsetBrush"), BorderBrush = Ink.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = pad, Child = child,
    };

    private static Border Static(string text, bool muted = false) => new()
    {
        Background = Ink.B("InsetBrush"), BorderBrush = Ink.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Height = 40, Padding = new Thickness(12, 0, 12, 0),
        Child = new TextBlock { Text = text, FontSize = 13, Foreground = muted ? Ink.Muted : Ink.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
    };

    /// <summary>Kafelek wyboru (saldo): wybrany = obwódka i tekst w kolorze akcentu.</summary>
    private static Button Choice(string text, bool selected, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold }, Height = 38, MinWidth = 64, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 4),
        };
        if (selected) { b.BorderBrush = Ink.Profit; b.Foreground = Ink.Profit; b.Background = Ink.Alpha("AccentColor", 0.14); }
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Zakładki / przełącznik segmentowy: tor w tle, wybrany segment w kolorze przycisku.</summary>
    private static Border Tabs(string[] names, int selected, Action<int> pick, double height)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < names.Length; i++)
        {
            var k = i;
            var b = new Button
            {
                Style = Kit.Res<Style>("ChipButton"), Content = names[i], Height = height, FontSize = 12.5, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0),
                Background = i == selected ? Ink.B("ControlBrush") : Brushes.Transparent, Foreground = i == selected ? Ink.Text : Ink.Muted,
            };
            b.Click += (_, _) => pick(k);
            sp.Children.Add(b);
        }
        return new Border { Background = Ink.B("InsetBrush"), BorderBrush = Ink.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Child = sp, VerticalAlignment = VerticalAlignment.Center };
    }

    private static Button FieldButton(UIElement face, double height) => new()
    {
        Style = Kit.Res<Style>("FieldButton"), Height = height, HorizontalAlignment = HorizontalAlignment.Stretch, Content = face,
    };

    /// <summary>Przycisk-lista: twarz + strzałka; klik otwiera menu (motyw: ContextMenu / MenuItem).</summary>
    private static Button DropButton(object face, double width, Action<ContextMenu> fill, double height = 34)
    {
        var g = Kit.Cols(1, 0);
        g.Children.Add(Kit.At(face is UIElement u ? u : new TextBlock { Text = (string)face, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, 0));
        g.Children.Add(Kit.At(Kit.Icon("IconChevronDown", 14, Ink.Soft), 1));
        var b = FieldButton(g, height);
        if (!double.IsNaN(width)) b.Width = width;
        b.Click += (_, _) =>
        {
            var m = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom, MinWidth = b.ActualWidth };
            fill(m);
            m.IsOpen = true;
        };
        return b;
    }

    private static Button Pick(string text, IEnumerable<(string Label, Action Click)> items)
    {
        var list = items.ToList();
        return DropButton(new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, double.NaN,
            m => { foreach (var (l, c) in list) m.Items.Add(Item(l, c)); }, 40);
    }

    private static MenuItem Item(string text, Action click)
    {
        var it = new MenuItem { Header = text };
        it.Click += (_, _) => click();
        return it;
    }

    private void AskPresetName(NewSessionDialog vm)
    {
        // pole nazwy w miejscu stopki: prosty Popup z polem i przyciskiem Save (bez drugiego dialogu nad dialogiem)
        var tb = new TextBox { Width = 220, Height = 32, Text = vm.PresetName ?? "", VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0) };
        var save = new Button { Style = Kit.Res<Style>("PrimaryButton"), Content = "Save preset", Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Children = { tb, save } };
        var pop = new Popup
        {
            PlacementTarget = _card, Placement = PlacementMode.Center, StaysOpen = false, AllowsTransparency = true,
            Child = new Border { Style = Kit.Res<Style>("Card"), BorderBrush = Ink.LineStrong, Padding = new Thickness(14), Child = new StackPanel { Children = { Kit.Small("Preset name", Ink.Soft, 12), sp } } },
        };
        ((FrameworkElement)((StackPanel)((Border)pop.Child).Child).Children[0]).Margin = new Thickness(0, 0, 0, 6);
        void Done() { if (tb.Text.Trim().Length == 0) return; pop.IsOpen = false; vm.SavePreset(tb.Text); }
        save.Click += (_, _) => Done();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Return) { Done(); e.Handled = true; } };
        pop.Opened += (_, _) => { tb.Focus(); tb.SelectAll(); };
        pop.IsOpen = true;
    }
}
