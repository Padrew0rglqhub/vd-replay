using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Ustawienia footprintu (CLUSTER): treść #1 lewa/prawa, imbalance (progi, filtr, skip zero), stacked, POC, Value Area,
/// custom step, filtr wolumenu, położenie świecy. Zmiany działają od razu; „Set as default” zapisuje je dla nowych wykresów.
/// Te same klocki co pozostałe narzędzia (<see cref="SettingsKit"/>).
/// </summary>
public sealed class FootprintSettingsView : UserControl
{
    /// <summary>Quick = wysuwane okienko nad paskiem (Enabled, treść, imbalance, POC/VA); Full = grupa Cluster w oknie Volume Analysis settings.</summary>
    public enum Kind { Quick, Full }
    private readonly Kind _kind;

    private static readonly (FpField Field, string Label)[] Fields =
    [
        (FpField.SellVolume, "Sell (Bid)"), (FpField.BuyVolume, "Buy (Ask)"), (FpField.Volume, "Volume"), (FpField.Delta, "Delta"),
        (FpField.DeltaPercent, "Delta %"), (FpField.Trades, "Trades"), (FpField.SellTrades, "Sell trades"), (FpField.BuyTrades, "Buy trades"),
        (FpField.BidAsk, "Bid x Ask"), (FpField.MaxOneTrade, "Max trade"), (FpField.AverageSize, "Avg size"),
    ];

    private readonly ChartViewModel _vm;
    private readonly StackPanel _root = new();
    private readonly SettingsKit _k;

    public FootprintSettingsView(ChartViewModel vm, Kind kind = Kind.Full)
    {
        _vm = vm; _kind = kind;
        var quick = kind == Kind.Quick;
        _root.Margin = quick ? new Thickness(14, 12, 14, 12) : new Thickness(20, 16, 20, 16);
        if (quick) _root.Width = VaToolSettingsView.QuickWidth; else _root.MaxWidth = 560;
        _root.HorizontalAlignment = HorizontalAlignment.Left;
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 12.5;
        _k = new SettingsKit(_root, () => _vm.FootprintChanged());
        Content = _root;
        Build();
    }

    private FootprintSettings S => _vm.Footprint;

    private void Build()
    {
        _k.Building = true;
        _k.Reset();
        var quick = _kind == Kind.Quick;
        _k.Title("Footprint", _vm.IsTickChart ? "Volume/tick charts: one footprint per candle (a trade split at the candle limit counts in both candles)." : quick ? "" : "Changes apply at once to this chart.");
        _k.Section("General");
        _k.SwitchRow("Enabled", () => S.Enabled, v => S.Enabled = v);
        if (quick) AddClusterViewButton();

        _k.Section("Footprint #1");
        ContentRow("Left content", () => S.LeftOn, v => S.LeftOn = v, () => S.Left, v => S.Left = v);
        ContentRow("Right content", () => S.RightOn, v => S.RightOn = v, () => S.Right, v => S.Right = v);

        if (!quick) BuildLayout();
        _k.Section("Imbalance (diagonal)");
        _k.SwitchRow("Imbalance", () => S.ImbalanceOn, v => S.ImbalanceOn = v);
        _k.SwitchRow("Skip zero", () => S.SkipZero, v => S.SkipZero = v);
        _k.Row("Level 1", _k.SwitchNum(() => S.Imb1On, v => S.Imb1On = v, () => S.Imb1, v => S.Imb1 = v, "%"));
        _k.Row("Level 2", _k.SwitchNum(() => S.Imb2On, v => S.Imb2On = v, () => S.Imb2, v => S.Imb2 = v, "%"));
        _k.Row("Level 3", _k.SwitchNum(() => S.Imb3On, v => S.Imb3On = v, () => S.Imb3, v => S.Imb3 = v, "%"));
        _k.Row("Stacked from", _k.SwitchNum(() => S.StackedOn, v => S.StackedOn = v, () => S.StackedCount, v => S.StackedCount = v, "levels"));

        _k.Section("POC and value area");
        _k.SwitchRow("Highlight POC", () => S.PocOn, v => S.PocOn = v);
        _k.Row("Value area", _k.SwitchNum(() => S.VaOn, v => S.VaOn = v, () => S.VaPercent, v => S.VaPercent = v, "%"));

        if (!quick)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            Button? def = null;
            def = _k.ActionButton("Set as default for new charts", () => { _vm.SaveFootprintAsDefault(); def!.Content = "Saved"; });
            buttons.Children.Add(def);
            buttons.Children.Add(_k.ActionButton("Reset", () => { _vm.ReplaceFootprint(new FootprintSettings()); Build(); }));
            _k.Add(buttons);
            _k.Note("History: cells are calculated and drawn only for candles this far back from the last data (in a replay: from T); older candles stay plain and scrolling left does not load more. All = no limit.");
        }
        _k.Building = false;
    }

    /// <summary>Przełącznik „Footprint view” (jak przycisk na karcie wykresu i klawisz Z): przybliża tak, by komórki miały liczby, i wraca.</summary>
    private void AddClusterViewButton()
    {
        Button? b = null;
        string Text() => _vm.ClusterViewActive ? "Footprint view: on (return)" : "Footprint view (Z)";
        b = _k.ActionButton(Text(), () => { _vm.ToggleClusterView(); b!.Content = Text(); });
        b.Margin = new Thickness(0, 8, 0, 0); b.HorizontalAlignment = HorizontalAlignment.Left;
        b.ToolTip = _vm.ClusterViewTip;
        _k.Add(b);
    }

    /// <summary>Treść połowy komórki: przełącznik (Off = połowa wyłączona) + typ danych z listy.</summary>
    private void ContentRow(string label, Func<bool> on, Action<bool> setOn, Func<FpField> get, Action<FpField> set)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        var sw = _k.Switch(on, setOn); sw.Margin = new Thickness(0, 0, 12, 0);
        p.Children.Add(sw);
        p.Children.Add(_k.Dropdown(Fields.Select(x => (x.Field, x.Label)), get, set, 130));
        _k.Row(label, p);
    }

    private void BuildLayout()
    {
        _k.Section("Layout");
        _k.Row("Candle", _k.Segment(
            ("Left", () => S.BarPlacement == FpPlacement.Left, () => S.BarPlacement = FpPlacement.Left),
            ("Center", () => S.BarPlacement == FpPlacement.Centered, () => S.BarPlacement = FpPlacement.Centered),
            ("Right", () => S.BarPlacement == FpPlacement.Right, () => S.BarPlacement = FpPlacement.Right)));
        _k.SwitchRow("Candle zone", () => S.CandleZone, v => S.CandleZone = v);
        _k.SwitchRow("Candles when zoomed out", () => S.ConvertToCandles, v => S.ConvertToCandles = v);
        _k.Row("Colour scale", _k.Segment(
            ("Per candle", () => S.MaxMode == 0, () => S.MaxMode = 0),
            ("Per view", () => S.MaxMode == 1, () => S.MaxMode = 1)));
        _k.Row("Custom step", _k.Num(() => S.CustomStep, v => S.CustomStep = v, "ticks"));
        _k.Row("Filtered value (imbalance)", _k.Num(() => S.FilteredValue, v => S.FilteredValue = v, ""));
    }
}
