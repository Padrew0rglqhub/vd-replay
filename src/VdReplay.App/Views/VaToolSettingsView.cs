using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Ustawienia narzędzi Volume Analysis (poza Cluster): ta sama treść jest w wysuwanym okienku paska (quick) i w grupie okna zębatka (full).
/// <c>group</c> = nazwa grupy z okna ustawień („Left profile”, „Step profile #2”…) albo nazwa narzędzia w okienku (wiele instancji naraz:
/// zwijane sekcje #1–#5, rozwinięta jedna). Wszystko z jednego zestawu klocków (<see cref="SettingsKit"/>).
/// </summary>
public sealed class VaToolSettingsView : UserControl
{
    private readonly ChartViewModel _vm;
    private readonly string _group;
    private readonly bool _quick;
    private readonly StackPanel _root = new();
    private readonly SettingsKit _k;

    /// <summary>Szerokość treści okienka szybkich ustawień (ta sama dla wszystkich narzędzi i dla CLUSTER).</summary>
    public const double QuickWidth = 340;

    public VaToolSettingsView(ChartViewModel vm, string group, bool quick)
    {
        _vm = vm; _group = group; _quick = quick;
        _root.Margin = quick ? new Thickness(14, 12, 14, 12) : new Thickness(20, 16, 20, 16);
        if (quick) _root.Width = QuickWidth; else _root.MaxWidth = 560;
        _root.HorizontalAlignment = HorizontalAlignment.Left;
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 12.5;
        _k = new SettingsKit(_root, () => _vm.VaChanged());
        Content = _root;
        Build();
    }

    private VaSettings V => _vm.Va;

    /// <summary>Grupa okna zębatka dla tego widoku (zębata): narzędzie z instancjami → instancja rozwinięta w okienku (inaczej #1).</summary>
    internal string SettingsGroup => VaSettingsNav.Group(_group, _k.OpenInstance);

    private void Build()
    {
        _k.Building = true;
        _k.Reset();
        switch (_group)
        {
            case "Left profile": SideProfile(V.Left, "Left profile"); break;
            case "Right profile": SideProfile(V.Right, "Right profile"); break;
            case "Step profile": StepQuick(); break;
            case var g when g.StartsWith("Custom VWAP #") && int.TryParse(g["Custom VWAP #".Length..], out var vid) && V.CustomVwaps.FirstOrDefault(x => x.Id == vid) is { } cv:
                CustomVwapFull(cv); break;
            case "VWAP": VwapQuick(); break;
            case "Time statistics": TimeStats(); break;
            case "Time histogram": TimeHist(); break;
            case "Order bubbles": BubblesSettings(); break;
            case "Big trades": PowerQuick(); break;
            case VaSettingsNav.PresetsGroup: PowerPresets(); break;
            case var g when g.StartsWith("Custom profile #") && int.TryParse(g["Custom profile #".Length..], out var cid) && V.CustomProfiles.FirstOrDefault(x => x.Id == cid) is { } cp:
                CustomProfileFull(cp); break;
            default:
                if (_group.StartsWith("Big trades #") && int.TryParse(_group[^1..], out var pi)) PowerFull(PowerSet[pi - 1], pi);
                else if (_group.StartsWith("VWAP #") && int.TryParse(_group[^1..], out var vi)) VwapFull(V.Vwaps[vi - 1], vi);
                else if (_group.StartsWith("Step profile #") && int.TryParse(_group[^1..], out var si)) StepFull(V.Steps[si - 1], si);
                else { _k.Title(_group); _k.Note("Not implemented yet."); }
                break;
        }
        _k.Building = false;
    }

    private const string HistoryNote = " History: the tool is calculated and drawn only this far back from the last data (in a replay: from T); older candles stay plain and scrolling left does not load more for this tool. All = no limit.";

    private void Title(string name) => _k.Title(name, _quick ? "" : "Changes apply at once to this chart.");

    // ───────────────────────── słowniki list ─────────────────────────
    private static readonly (VaField F, string L)[] Fields =
        [(VaField.Volume, "Volume"), (VaField.BuyVolume, "Buy volume"), (VaField.SellVolume, "Sell volume"), (VaField.Delta, "Delta"), (VaField.Trades, "Trades"), (VaField.BuySell, "Buy/Sell (Ask/Bid)")];
    private static readonly (VaUnit U, string L)[] Units = Enum.GetValues<VaUnit>().Select(u => (u, u.ToString())).ToArray();
    private static readonly (VaPrice P, string L)[] Prices =
        [(VaPrice.Open, "Open"), (VaPrice.High, "High"), (VaPrice.Low, "Low"), (VaPrice.Close, "Close"), (VaPrice.HL2, "HL/2"), (VaPrice.HLC3, "HLC/3"), (VaPrice.OHLC4, "OHLC/4")];

    private static string FieldName(VaField f) => Fields.First(x => x.F == f).L;
    private static string PeriodName(int v, VaUnit u) { var s = u.ToString(); return v + " " + (v == 1 ? s[..^1] : s); }

    private Button Swatch(VdReplay.Core.OrderFlow.ProfileLook s) => _k.ColorSwatch(() => s.Color, c => s.Color = c, () => s.Opacity, o => s.Opacity = o);

    private void DataType(Func<VaField> get, Action<VaField> set, bool withBuySell = true) =>
        _k.Row("Data type", _k.Dropdown(Fields.Where(x => withBuySell || x.F != VaField.BuySell).Select(x => (x.F, x.L)), get, set));

    private void PocVa(Func<bool> poc, Action<bool> setPoc, Func<bool> va, Action<bool> setVa, Func<int> vaPct, Action<int> setVaPct, Func<bool> labels, Action<bool> setLabels)
    {
        _k.Section("POC and value area");
        _k.SwitchRow("Highlight POC", poc, setPoc);
        _k.Row("Value area", _k.SwitchNum(va, setVa, vaPct, setVaPct, "%"));
        _k.SwitchRow("Labels POC / VAH / VAL", labels, setLabels);
    }

    // ───────────────────────── profile ─────────────────────────
    private void SideProfile(SideProfileSettings s, string title)
    {
        Title(title);
        _k.Section("General");
        _k.SwitchRow("Enabled", () => s.Enabled, v => s.Enabled = v);
        DataType(() => s.Field, f => s.Field = f);
        _k.Row("Color", Swatch(s));
        _k.Section("Periods");
        _k.Checks(Enum.GetValues<VaPeriod>().Select(p => (VaPeriods.Label(p), (Func<bool>)(() => s.Has(p)), (Action<bool>)(on => { if (on != s.Has(p)) s.Toggle(p); }))));
        if (_quick) return;
        _k.Section("Histogram");
        _k.Row("Width", _k.Num(() => s.WidthPercent, v => s.WidthPercent = v, "% chart"));
        PocVa(() => s.PocOn, v => s.PocOn = v, () => s.VaOn, v => s.VaOn = v, () => s.VaPercent, v => s.VaPercent = v, () => s.Labels, v => s.Labels = v);
        _k.Note("Left profile is measured up to the left edge of the chart, Right profile up to the last candle (in a replay: up to T).");
    }

    private void StepBody(StepProfileSettings s)
    {
        DataType(() => s.Field, f => s.Field = f);
        _k.Row("Mode", _k.Segment(("Period", () => s.Mode == StepMode.Period, () => s.Mode = StepMode.Period), ("Session", () => s.Mode == StepMode.Session, () => s.Mode = StepMode.Session)));
        _k.Row("Side", _k.Segment(("Left", () => s.Side == StepSide.Left, () => s.Side = StepSide.Left), ("Right", () => s.Side == StepSide.Right, () => s.Side = StepSide.Right)));
        var period = _k.Row("Period", _k.NumDropdown(() => s.Value, v => s.Value = v, Units, () => s.Unit, u => s.Unit = u));
        var session = _k.Row("Session", _k.Dropdown(Sessions, () => s.Session, v => s.Session = v, 110));
        var from = _k.Row("From", _k.Time(() => s.CustomFromMin, v => s.CustomFromMin = v));
        var to = _k.Row("To", _k.Time(() => s.CustomToMin, v => s.CustomToMin = v));
        _k.OnRefresh(() =>
        {
            var ses = s.Mode == StepMode.Session;
            period.Visibility = ses ? Visibility.Collapsed : Visibility.Visible;
            session.Visibility = ses ? Visibility.Visible : Visibility.Collapsed;
            var cu = ses && s.Session == StepSession.Custom ? Visibility.Visible : Visibility.Collapsed;
            from.Visibility = to.Visibility = cu;
        });
    }

    private static readonly (StepSession S, string L)[] Sessions = [(StepSession.Eth, "ETH"), (StepSession.Rth, "RTH"), (StepSession.Custom, "Custom")];

    private static string StepWhen(StepProfileSettings s) => s.Mode == StepMode.Session ? s.SessionLabel : PeriodName(s.Value, s.Unit);

    /// <summary>Okienko STEP PROFILE: pięć instancji jako zwijane sekcje (rozwinięta pierwsza włączona).</summary>
    private void StepQuick()
    {
        Title("Step profile");
        var open = Math.Max(0, Array.FindIndex(V.Steps, x => x.Enabled));
        for (var i = 0; i < V.Steps.Length; i++)
        {
            var s = V.Steps[i];
            _k.Instance("#" + (i + 1), () => FieldName(s.Field) + " · " + StepWhen(s) + " · " + StepSideGeometry.Letter(s.Side), () => s.Enabled, v => s.Enabled = v, () => StepBody(s), i == open, Swatch(s));
        }
    }

    private void StepFull(StepProfileSettings s, int n)
    {
        Title("Step profile #" + n);
        _k.Section("General");
        _k.SwitchRow("Enabled", () => s.Enabled, v => s.Enabled = v);
        StepBody(s);
        _k.Section("Histogram");
        _k.Row("Width", _k.Num(() => s.WidthPercent, v => s.WidthPercent = v, "% period"));
        _k.Row("Color", Swatch(s));
        PocVa(() => s.PocOn, v => s.PocOn = v, () => s.VaOn, v => s.VaOn = v, () => s.VaPercent, v => s.VaPercent = v, () => s.Labels, v => s.Labels = v);
        _k.Note("Side: Right grows to the right of the vertical line where the period starts, Left to the left; two instances of the same period (e.g. #1 Delta Left, #2 Volume Right) sit back to back on that line.");
        _k.Note("Period: a profile for every period in view; borders are the same as for VWAP (multiples of the period; days start at 18:00 New York). Session: one profile per session — ETH is the whole trading day (18:00 to 17:00 New York), RTH the same hours as the RTH switch of the chart (NQ/ES 09:30-16:00, MGC 08:20-13:30 New York), Custom is From-To in the chart time zone (To before From = over midnight)." + HistoryNote);
    }

    private void CustomProfileFull(CustomProfile cp)
    {
        Title("Custom profile");
        _k.Section("Main content");
        DataType(() => cp.Field, f => cp.Field = f);
        _k.Row("Custom step", _k.Num(() => cp.CustomStep, v => cp.CustomStep = v, "ticks"));
        _k.Row("Width", _k.Num(() => cp.WidthPercent, v => cp.WidthPercent = v, "% range"));
        _k.SwitchRow("Show total", () => cp.ShowTotals, v => cp.ShowTotals = v);
        PocVa(() => cp.PocOn, v => cp.PocOn = v, () => cp.VaOn, v => cp.VaOn = v, () => cp.VaPercent, v => cp.VaPercent = v, () => cp.Labels, v => cp.Labels = v);
        var del = _k.ActionButton("Delete profile", () => { V.CustomProfiles.Remove(cp); _vm.VaChanged(); OnDeleted?.Invoke(); });
        del.Margin = new Thickness(0, 14, 0, 0); del.HorizontalAlignment = HorizontalAlignment.Left;
        _k.Add(del);
        _k.Note("The range is set by two clicks on the chart; drag its edges to change it, Delete removes it.");
    }

    // ───────────────────────── Big trades ─────────────────────────
    private static readonly (PtDisplay D, string L)[] Displays = [(PtDisplay.Area, "Trades area"), (PtDisplay.Circle, "Circle"), (PtDisplay.Square, "Square"), (PtDisplay.Triangle, "Triangle")];
    private static readonly (PtColoring C, string L)[] Colorings = [(PtColoring.Default, "Default"), (PtColoring.ByDelta, "By delta"), (PtColoring.ByFilteredVolume, "By filtered volume")];
    private static readonly (PtSide S, string L)[] PtSides = [(PtSide.All, "All"), (PtSide.Buy, "Buy"), (PtSide.Sell, "Sell")];
    private static readonly (PtSession S, string L)[] PtSessions = [(PtSession.None, "None"), (PtSession.Eth, "ETH"), (PtSession.Rth, "RTH"), (PtSession.Custom, "Custom")];

    /// <summary>Krótkie okienko z paska: Enable (w nagłówku instancji), Total volume, Time interval, Display mode; reszta pod zębatką.</summary>
    private void PowerBody(PowerTradeSettings s)
    {
        _k.Row("Total volume", _k.Num(() => s.TotalVolume, v => s.TotalVolume = v, ""));
        _k.Row("Time interval", _k.Num(() => s.IntervalSec, v => s.IntervalSec = v, "s"));
        _k.Row("Display mode", _k.Dropdown(Displays.Select(x => (x.D, x.L)), () => s.Display, v => s.Display = v, 130));
    }

    private void PowerQuick()
    {
        Title("Big trades");
        PresetPicker();
        _k.SwitchRow("Show table", () => V.PowerTable, v => V.PowerTable = v);
        if (PowerPresetStore.Enabled) _k.Row("Edit instances for", _k.Dropdown(PartChoices, () => _vm.PowerEditRth, v => { _vm.PowerEditRth = v; Rebuild(); }, 110));
        _k.Section("Instances");
        var set = PowerSet;
        var open = Math.Max(0, Array.FindIndex(set, x => x.Enabled));
        for (var i = 0; i < set.Length; i++)
        {
            var s = set[i];
            _k.Instance("#" + (i + 1), () => s.TotalVolume.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ') + " in " + s.IntervalSec + " s", () => s.Enabled, v => s.Enabled = v, () => PowerBody(s), i == open);
        }
    }

    private static readonly (PresetSession S, string L)[] PresetSessions = [(PresetSession.Any, "Any"), (PresetSession.Eth, "ETH (outside RTH)"), (PresetSession.Rth, "RTH")];
    private static readonly (bool Rth, string L)[] PartChoices = [(false, "ETH"), (true, "RTH")];

    /// <summary>Zestaw instancji #1-#5, który okienko edytuje: część ETH albo RTH (domyślnie ta, w której jest teraz ostatnia świeca); bez presetów zawsze jedyny zestaw.</summary>
    private PowerTradeSettings[] PowerSet => PowerPresetStore.Enabled ? V.PowerFor(_vm.PowerEditRth) : V.Power;

    /// <summary>Aktywne presety Big trades tego wykresu — osobno dla części ETH i RTH dnia, oba działają naraz; ręczny wybór trwa do zmiany instrumentu. Ustawienia niżej zapisują się do presetu wybranej części.</summary>
    private void PresetPicker()
    {
        if (!PowerPresetStore.Enabled) return;
        var book = PowerPresetStore.Book;
        _k.Section("Presets in use");
        _k.Row("ETH", _k.Dropdown(book.Presets.Select(p => (p, p.Name)), () => _vm.PowerPreset ?? book.Default, v => _vm.SelectPowerPreset(v, false), 170));
        _k.Row("RTH", _k.Dropdown(book.Presets.Select(p => (p, p.Name)), () => _vm.PowerPresetRth ?? book.Default, v => _vm.SelectPowerPreset(v, true), 170));
    }

    /// <summary>Okno ustawień: lista presetów Big trades — nazwa, przypisanie (instrument, sesja), dodawanie i usuwanie.</summary>
    private void PowerPresets()
    {
        Title("Big trades presets");
        if (!PowerPresetStore.Enabled) { _k.Note("Presets are not available here."); return; }
        var book = PowerPresetStore.Book;
        PresetPicker();
        _k.Section("Presets");
        var instruments = new[] { ("", "Any") }.Concat(Instrument.All.Select(i => (i.UiName, i.UiName))).ToList();
        foreach (var p in book.Presets.ToList())
        {
            _k.Fold(p.Name + (p.IsDefault ? " (default)" : ""), () =>
            {
                _k.Row("Name", _k.TextField(() => p.Name, v => { book.Rename(p, v); _vm.PowerPresetsEdited(); Rebuild(); }));
                if (p.IsDefault) { _k.Note("Loaded when no other preset fits the chart. It cannot be deleted or assigned."); return; }
                if (p.Instrument is { } cur && instruments.All(x => x.Item1 != cur)) instruments.Add((cur, cur));
                _k.Row("Instrument", _k.Dropdown(instruments, () => p.Instrument ?? "", v => { p.Instrument = v.Length == 0 ? null : v; _vm.PowerPresetsEdited(); }, 130));
                _k.Row("Session part", _k.Dropdown(PresetSessions.Select(x => (x.S, x.L)), () => p.Session, v => { p.Session = v; _vm.PowerPresetsEdited(); }, 110));
                _k.Row("", _k.ActionButton("Delete preset", () => { book.Remove(p); _vm.PowerPresetsEdited(); Rebuild(); }));
            }, open: ReferenceEquals(p, _vm.PowerPreset) || ReferenceEquals(p, _vm.PowerPresetRth));
        }
        _k.Row("", _k.ActionButton("Add preset (copy of the current settings)", () =>
        {
            var rth = _vm.PowerEditRth;
            var p = book.Add("New preset", V, rth);
            _vm.SelectPowerPreset(p, rth); _vm.PowerPresetsEdited(); Rebuild();
        }));
        _k.Note("Session part is the time of day of the trades: ETH = outside the instrument's regular hours (Asia, London), RTH = its regular hours. A chart uses two presets at once, one for each part, on the same chart. When a chart opens or its instrument changes, each part loads the best matching preset: instrument + that part, then instrument + Any, then any instrument + that part; if nothing fits, the default one. A preset with neither instrument nor session part is only for picking by hand. Picking a preset by hand holds until the instrument changes. Changes you make in the Big trades settings are saved into the preset of the part being edited (shared by all charts using it).");
    }

    private void Rebuild() => Dispatcher.BeginInvoke(new Action(Build));

    private Button PtColor(Func<string?> get, Action<string?> set, string defaultKey) => _k.ColorSwatch(get, set, () => 100, _ => { }, defaultKey, showOpacity: false);

    private void PowerFull(PowerTradeSettings s, int n)
    {
        Title("Big trades #" + n);
        _k.Fold("General", () =>
        {
            _k.SwitchRow("Enable", () => s.Enabled, v => s.Enabled = v);
            _k.Row("Total volume", _k.Num(() => s.TotalVolume, v => s.TotalVolume = v, ""));
            _k.Row("Time interval, sec", _k.Num(() => s.IntervalSec, v => s.IntervalSec = v, "s"));
            _k.Row("Basis volume interval, sec", _k.Num(() => s.BasisSec, v => s.BasisSec = v, "s"));
            _k.Row("Filtration side", _k.Dropdown(PtSides.Select(x => (x.S, x.L)), () => s.Side, v => s.Side = v, 110));
            _k.SwitchRow("Filtering volume by same price", () => s.SameLevel, v => s.SameLevel = v);
        });
        _k.Fold("Advance", () =>
        {
            _k.Row("Min trade volume", _k.Num(() => s.MinTrade, v => s.MinTrade = v, ""));
            _k.Row("Max trade volume", _k.Num(() => s.MaxTrade, v => s.MaxTrade = v, ""));
            _k.Row("Max zone height, ticks", _k.Num(() => s.MaxZoneTicks, v => s.MaxZoneTicks = v, ""));
            _k.Row("Min zone height, ticks", _k.Num(() => s.MinZoneTicks, v => s.MinZoneTicks = v, ""));
            _k.Row("Filter by Delta, % (0 = off)", _k.Num(() => s.FilterDelta, v => s.FilterDelta = v, "%"));
            _k.Row("Filter by Basis ratio, % (0 = off)", _k.Num(() => s.FilterBasis, v => s.FilterBasis = v, "%"));
            _k.Row("Session", _k.Dropdown(PtSessions.Select(x => (x.S, x.L)), () => s.Session, v => s.Session = v, 110));
            var from = _k.Row("From", _k.Time(() => s.CustomFromMin, v => s.CustomFromMin = v));
            var to = _k.Row("To", _k.Time(() => s.CustomToMin, v => s.CustomToMin = v));
            _k.OnRefresh(() => from.Visibility = to.Visibility = s.Session == PtSession.Custom ? Visibility.Visible : Visibility.Collapsed);
        });
        _k.Fold("Style", () =>
        {
            _k.Row("Display mode", _k.Dropdown(Displays.Select(x => (x.D, x.L)), () => s.Display, v => s.Display = v, 130));
            _k.SwitchRow("Show value", () => s.ShowValue, v => s.ShowValue = v);
            var font = new StackPanel { Orientation = Orientation.Horizontal };
            font.Children.Add(_k.Num(() => s.ValueFontSize, v => s.ValueFontSize = v, "pt", 74));
            var bold = _k.Check("B", () => s.ValueBold, v => s.ValueBold = v); bold.Margin = new Thickness(10, 0, 0, 0); bold.FontWeight = FontWeights.Bold;
            font.Children.Add(bold);
            _k.Row("Value font size", font);
            _k.Row("Value color", PtColor(() => s.ValueColor, c => s.ValueColor = c, "TextBrush"));
            _k.Row("Min size (px)", _k.Num(() => s.MinSizePx, v => s.MinSizePx = v, "px"));
            _k.Row("Max size (px)", _k.Num(() => s.MaxSizePx, v => s.MaxSizePx = v, "px"));
            _k.Row("Coloring view mode", _k.Dropdown(Colorings.Select(x => (x.C, x.L)), () => s.Coloring, v => s.Coloring = v, 150));
            _k.Row("Play up alert sound", SoundRow(() => s.SoundUpOn, v => s.SoundUpOn = v, () => s.SoundUpFile, f => s.SoundUpFile = f));
            _k.Row("Play down alert sound", SoundRow(() => s.SoundDownOn, v => s.SoundDownOn = v, () => s.SoundDownFile, f => s.SoundDownFile = f));
            var def = new StackPanel { Orientation = Orientation.Horizontal };
            def.Children.Add(new TextBlock { Text = "Up", Foreground = (Brush)Application.Current.FindResource("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            def.Children.Add(PtColor(() => s.UpColor, c => s.UpColor = c, "ImbBuyBrush"));
            def.Children.Add(new TextBlock { Text = "Down", Foreground = (Brush)Application.Current.FindResource("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) });
            def.Children.Add(PtColor(() => s.DownColor, c => s.DownColor = c, "ImbSellBrush"));
            _k.Row("Default style", def);
            _k.Row("Highlight style", PtColor(() => s.HighlightColor, c => s.HighlightColor = c, "TextBrush"));
        });
        _k.Fold("Info content", () =>
        {
            _k.SwitchRow("Show volume", () => s.InfoVolume, v => s.InfoVolume = v);
            _k.SwitchRow("Show buy volume", () => s.InfoBuy, v => s.InfoBuy = v);
            _k.SwitchRow("Show sell volume", () => s.InfoSell, v => s.InfoSell = v);
            _k.SwitchRow("Show delta percent", () => s.InfoDelta, v => s.InfoDelta = v);
            _k.SwitchRow("Show basis ratio percent", () => s.InfoBasis, v => s.InfoBasis = v);
        });
        _k.Note("A zone is where at least Total volume traded inside Time interval; zones do not overlap. Session counts only the trades inside ETH / RTH / Custom (chart time zone), like Step profile. Hover a marker for the info bubble. Alert sounds play only for new zones while a replay is playing. Ticks are read from the visible range only (up to 12 hours) and, in a replay, only up to T." + HistoryNote);
    }

    private StackPanel SoundRow(Func<bool> on, Action<bool> setOn, Func<string> file, Action<string> setFile)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        var sw = _k.Switch(on, setOn); sw.Margin = new Thickness(0, 0, 10, 0);
        p.Children.Add(sw); p.Children.Add(_k.FilePick(file, setFile));
        return p;
    }

    // ───────────────────────── Order bubbles ─────────────────────────
    private static readonly (BubbleShow M, string L)[] BubbleShows = [(BubbleShow.All, "All"), (BubbleShow.AbsorbedOnly, "Absorbed only"), (BubbleShow.HideAbsorbed, "Hide absorbed")];
    private static readonly (BubbleStyle S, string L)[] BubbleStyles = [(BubbleStyle.Glossy, "Glossy"), (BubbleStyle.Flat, "Flat"), (BubbleStyle.Ring, "Ring")];

    private void BubblesSettings()
    {
        var s = V.Bubbles;
        Title("Order bubbles");
        _k.Section("General");
        _k.SwitchRow("Enabled", () => s.Enabled, v => s.Enabled = v);
        _k.Section("Filter");
        _k.Row("Min size", _k.Num(() => s.MinSize, v => s.MinSize = v, "contracts"));
        _k.Row("Aggregation", _k.Num(() => s.AggregationMs, v => s.AggregationMs = v, "ms"));
        _k.Section("Absorption");
        _k.SwitchRow("Detect absorption", () => s.DetectAbsorption, v => s.DetectAbsorption = v);
        _k.Row("Follow-through", _k.Num(() => s.AbsorbTicks, v => s.AbsorbTicks = v, "ticks"));
        _k.Row("Window", _k.Num(() => s.AbsorbSeconds, v => s.AbsorbSeconds = v, "s"));
        _k.Row("Show", _k.Dropdown(BubbleShows.Select(x => (x.M, x.L)), () => s.ShowMode, v => s.ShowMode = v, 130));
        _k.Section("Bubble");
        _k.Row("Style", _k.Dropdown(BubbleStyles.Select(x => (x.S, x.L)), () => s.Style, v => s.Style = v, 110));
        _k.Row("Min radius", _k.Num(() => s.MinRadius, v => s.MinRadius = v, "px"));
        _k.Row("Max radius", _k.Num(() => s.MaxRadius, v => s.MaxRadius = v, "px"));
        _k.Row("Opacity", _k.Num(() => s.Opacity, v => s.Opacity = v, "/ 255"));
        _k.SwitchRow("Center on bar", () => s.CenterOnBar, v => s.CenterOnBar = v);
        _k.SwitchRow("Show text", () => s.ShowText, v => s.ShowText = v);
        _k.Row("Highlight newest", _k.Num(() => s.NewestSeconds, v => s.NewestSeconds = v, "s"));
        _k.Section("Lines");
        _k.Row("Level lines", _k.Num(() => s.LineCount, v => s.LineCount = v, "largest"));
        _k.Section("Colors");
        _k.Row("Buy", PtColor(() => s.BuyColor, c => s.BuyColor = c, "ImbBuyBrush"));
        _k.Row("Sell", PtColor(() => s.SellColor, c => s.SellColor = c, "ImbSellBrush"));
        if (!_quick) _k.Note("An order is a run of trades of the same side where each trade comes within Aggregation of the previous one; its price is the VWAP of the run. Orders of at least Min size are drawn; the one still running at T is drawn too. After an order ends, the next Window seconds are watched: price moving Follow-through ticks the order's way = followed through, no such move = absorbed (ring with a cross). Highlight newest rings bubbles that ended within that many seconds of T (replay). Level lines mark the largest bubbles on the right edge (0 = off)." + HistoryNote);
    }

    // ───────────────────────── Time histogram / statistics ─────────────────────────
    private void TimeHist()
    {
        var t = V.TimeHist;
        Title("Time histogram");
        _k.Section("General");
        _k.SwitchRow("Enabled", () => t.Enabled, v => t.Enabled = v);
        DataType(() => t.Field, f => t.Field = f, withBuySell: false);
        _k.Section("Bars");
        _k.Row("Height", _k.Num(() => t.HeightPercent, v => t.HeightPercent = v, "% price"));
        _k.Row("Max value", _k.Segment(("Full history", () => t.FullHistory, () => t.FullHistory = true), ("Visible", () => !t.FullHistory, () => t.FullHistory = false)));
        if (!_quick) _k.Note("One bar per candle at the bottom of the chart; it replaces the plain volume bars while on. Full history applies to Volume; the other data types scale to the visible candles. Delta shows |delta|, green above zero." + HistoryNote);
    }

    private void TimeStats()
    {
        var t = V.TimeStats;
        Title("Time statistics");
        _k.Section("General");
        _k.SwitchRow("Enabled", () => t.Enabled, v => t.Enabled = v);
        _k.Section("Rows under the candles");
        var reset = new Button { Content = "Reset order", MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), FontSize = 12 };
        reset.Click += (_, _) => { t.ResetOrder(); _k.Changed(); };
        _k.Row("Order, top to bottom", reset);
        _k.ReorderList(() => t.Order, TimeStatsCalc.Name, c => t.Has(c), (c, on) => { if (on != t.Has(c)) t.Toggle(c); }, (c, to) => t.Move(c, to));
        if (!_quick) _k.Note("One row per ticked item, one cell per candle; the row name is on the right, in the price axis. Rows are drawn in the order of this list, top to bottom: drag the dots, use the arrows or press Alt+Up / Alt+Down. Unticked rows keep their place. Cells show numbers when a candle is wide enough." + HistoryNote);
    }

    // ───────────────────────── VWAP ─────────────────────────
    private void VwapQuick()
    {
        Title("VWAP");
        var open = Math.Max(0, Array.FindIndex(V.Vwaps, x => x.Enabled));
        for (var i = 0; i < V.Vwaps.Length; i++)
        {
            var s = V.Vwaps[i];
            _k.Instance("#" + (i + 1), () => PeriodName(s.Value, s.Unit) + (s.ShowStd ? " · bands" : ""), () => s.Enabled, v => s.Enabled = v,
                () =>
                {
                    _k.Row("Period", _k.NumDropdown(() => s.Value, v => s.Value = v, Units, () => s.Unit, u => s.Unit = u));
                }, i == open);
        }
    }

    private void VwapFull(VwapSettings s, int n)
    {
        Title("VWAP #" + n);
        _k.Section("General");
        _k.SwitchRow("Enabled", () => s.Enabled, v => s.Enabled = v);
        _k.Row("Period", _k.NumDropdown(() => s.Value, v => s.Value = v, Units, () => s.Unit, u => s.Unit = u));
        VwapCalc(s, rolling: true, extensions: true);
        _k.Note("The line restarts at every period border (multiples of the period; days start at 18:00 New York). The value of the hovered candle is shown in the OHLC line, the last value on the price axis." + HistoryNote);
    }

    private void CustomVwapFull(CustomVwap cv)
    {
        var s = cv.Cfg;
        Title("Custom VWAP");
        _k.Section("Mode");
        _k.Row("Mode", _k.Segment(("Anchored", () => !cv.Custom, () => cv.Custom = false), ("Custom", () => cv.Custom, () => { cv.Custom = true; if (cv.RightSec <= cv.LeftSec) cv.RightSec = cv.LeftSec + 1800; })));
        string T(long sec) => VdReplay.Core.Charting.MarketTime.ToDisplay(sec).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        _k.Row("Left range", new TextBlock { Text = T(cv.LeftSec) });
        if (cv.Custom) _k.Row("Right range", new TextBlock { Text = T(cv.RightSec) });
        VwapCalc(s, rolling: false, extensions: false);
        var del = _k.ActionButton("Delete VWAP", () => { V.CustomVwaps.Remove(cv); _vm.VaChanged(); OnDeleted?.Invoke(); });
        del.Margin = new Thickness(0, 14, 0, 0); del.HorizontalAlignment = HorizontalAlignment.Left;
        _k.Add(del);
        _k.Note("Click on the chart sets the anchor; drag the vertical lines to move it. Anchored runs to the last candle, Custom to the right line. Times are in the chart time zone (" + VdReplay.Core.Charting.MarketTime.DisplayLabel + ").");
    }

    private void VwapCalc(VwapSettings s, bool rolling, bool extensions)
    {
        _k.Section("Calculation");
        _k.Row("Price type", _k.Dropdown(Prices.Select(x => (x.P, x.L)), () => s.Price, p => s.Price = p, 110));
        if (rolling)
        {
            _k.Row("Type", _k.Segment(("Cumulative", () => !s.Rolling, () => s.Rolling = false), ("Rolling", () => s.Rolling, () => s.Rolling = true)));
            _k.Row("Rolling period", _k.Num(() => s.RollingPeriod, v => s.RollingPeriod = v, "candles"));
        }
        _k.SwitchRow("Price marker", () => s.ShowPriceMarker, v => s.ShowPriceMarker = v);
        _k.SwitchRow("Label", () => s.ShowLabel, v => s.ShowLabel = v);
        _k.Section("Standard deviation");
        _k.SwitchRow("Show", () => s.ShowStd, v => s.ShowStd = v);
        _k.Row("Calculation", _k.Segment(("Std deviation", () => s.StdType == VwapStdType.StandardDeviation, () => s.StdType = VwapStdType.StandardDeviation), ("VWAP variance", () => s.StdType == VwapStdType.VwapVariance, () => s.StdType = VwapStdType.VwapVariance)));
        _k.Checks(Enumerable.Range(0, 5).Select(b => ("Band " + VwapSettings.BandMultipliers[b].ToString("0.0", CultureInfo.InvariantCulture) + "×", (Func<bool>)(() => s.BandOn[b]), (Action<bool>)(on => s.BandOn[b] = on))), 3);
        _k.Section("Maximum permissible deviation");
        _k.Row("MPD", _k.SwitchNum(() => s.ShowMpd, v => s.ShowMpd = v, () => s.MpdValue, v => s.MpdValue = v, "dev."));
        if (extensions)
        {
            _k.Section("Forward extensions");
            _k.Row("Extend last periods", _k.SwitchNum(() => s.ForwardExtensions, v => s.ForwardExtensions = v, () => s.ForwardCount, v => s.ForwardCount = v, ""));
        }
    }

    /// <summary>Obiekt usunięty z jego okna ustawień — okno trzeba zamknąć.</summary>
    public event Action? OnDeleted;
}
