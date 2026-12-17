using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

public partial class ChartCardView : UserControl
{
    private ChartViewModel? _vm;

    public ChartCardView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        // klik gdziekolwiek w karcie = ten wykres jest aktywny (symbol z listy po lewej, krok „świeca”)
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => _vm?.Owner?.SetActive(_vm)), true);
    }

    // ───────────────────────── okno panelu: menu menu, odpinanie, maksymalizacja, zamknięcie ─────────────────────────
    private void OnMenuClick(object sender, RoutedEventArgs e) { if (_vm?.Owner is { } ws) PanelMenu.Show(ws, _vm.Id, MenuButton); }
    private void OnGetDataClick(object sender, RoutedEventArgs e) => GetDataWindow.Open(Window.GetWindow(this), _vm?.Instrument.UiName);
    private void OnDetachClick(object sender, RoutedEventArgs e) { if (_vm?.Owner is { } ws) PanelActions.Detach(ws, _vm.Id); }
    private void OnPinClick(object sender, RoutedEventArgs e) { if (_vm?.Owner is { } ws) PanelActions.Pin(ws, _vm.Id); }
    private void OnMaximizeClick(object sender, RoutedEventArgs e) { if (_vm?.Owner is { } ws) PanelActions.Maximize(ws, _vm.Id, this); }
    private void OnCloseChartClick(object sender, RoutedEventArgs e) { if (_vm?.Owner is { } ws) PanelActions.Close(ws, _vm.Id, false); }

    private Popup? _pickPopup;

    private static Popup NewPopup(UIElement target, PlacementMode mode) =>
        new() { StaysOpen = false, AllowsTransparency = true, Placement = mode, PlacementTarget = target };

    /// <summary>Przycisk Indicators: okienko wyboru z wyszukiwaniem (lista z rejestru wskaźników).</summary>
    private void OnIndicatorsClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _pickPopup ??= NewPopup(IndicatorsButton, PlacementMode.Bottom);
        _pickPopup.VerticalOffset = 6;
        var card = BuildIndicatorPicker(_vm);
        _pickPopup.Child = card;
        _pickPopup.IsOpen = true;
        if (card.Tag is TextBox box) Dispatcher.BeginInvoke(() => box.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    internal Border BuildIndicatorPicker(ChartViewModel vm, string query = "") => IndicatorViews.Picker(vm, () => { if (_pickPopup is not null) _pickPopup.IsOpen = false; }, query);

    /// <summary>Przyciski wiersza legendy wskaźnika (oko, zębatka, kod, kosz) i ^ / v pod legendą.</summary>
    private void OnIndicatorAction(string id, string action, Rect row)
    {
        if (_vm is null) return;
        switch (action)
        {
            case "eye": _vm.SetIndicatorHidden(id, !_vm.Indicators.IsHidden(id)); break;
            case "gear": OpenIndicatorSettings(id, row); break;
            case "trash":
                _vm.RemoveIndicator(id);
                break;
            case "collapse": _vm.SetLegendCollapsed(!_vm.Indicators.LegendCollapsed); Chart.RefreshLegend(); break;
            // "code": wbudowane wskaźniki nie mają kodu (przycisk wyszarzony z dymkiem); własne — edytor
            case "code" when VdReplay.Core.Custom.CustomCatalog.NameOf(id) is { } cname: CustomIndicatorUi.Edit(Window.GetWindow(this), cname, _vm); break;
        }
    }

    /// <summary>Okienko ustawień tylko jednego wskaźnika, pod jego wierszem legendy.</summary>
    private void OpenIndicatorSettings(string id, Rect row)
    {
        if (_vm is null) return;
        IndicatorSettingsWindow.Open(_vm, id, Window.GetWindow(this));
    }

    private TradingHub? _hub;

    /// <summary>Klik w wiersz historii: aktywny wykres tego symbolu przewija się do trade'u (replay stoi).</summary>
    private void OnShowTrade(string underlying, long entryUs, long exitUs)
    {
        if (_vm is null || _vm.IsTpo || _vm.Owner is not { } ws || !ReferenceEquals(ws.Active, _vm) || _vm.Instrument.UiName != underlying) return;
        Chart.ShowTimeRange(entryUs / 1_000_000, exitUs / 1_000_000);
    }

    private void Attach()
    {
        if (_vm is not null) { _vm.TpoChanged -= OnTpoChanged; }
        if (_vm is not null) { _vm.CandlesChanged -= OnCandles; _vm.OlderFinished -= OnOlderFinished; _vm.FootprintStateChanged -= UpdateFootprint; _vm.ClusterViewRequested -= OnClusterViewRequested; _vm.ScrollToLastRequested -= OnScrollToLast; _vm.OptionsChanged -= OnOptions; _vm.DrawToolChanged -= OnDrawTool; _vm.DrawingsRefresh -= OnDrawingsRefresh; }
        if (_hub is not null) { _hub.ShowTradeRequested -= OnShowTrade; _hub = null; }
        _vm = DataContext as ChartViewModel;
        if (_vm is null) { Chart.SetTrading(null); return; }
        _vm.CandlesChanged += OnCandles;
        _vm.OlderFinished += OnOlderFinished;
        _vm.FootprintStateChanged += UpdateFootprint;
        _vm.ClusterViewRequested += OnClusterViewRequested;
        _vm.ScrollToLastRequested += OnScrollToLast;
        _vm.OptionsChanged += OnOptions;
        _vm.DrawToolChanged += OnDrawTool;
        _vm.DrawingsRefresh += OnDrawingsRefresh;
        _vm.TpoChanged += OnTpoChanged;
        if (_vm.IsTpo)
        {
            // panel TPO Chart: zamiast wykresu świec (i jego lewego paska rysunków) profil TPO na całą szerokość
            _tpoView ??= new TpoChartView(_vm);
            TpoHost.Content = _tpoView;
            Chart.Visibility = Visibility.Collapsed; DrawBarHost.Visibility = Visibility.Collapsed; ObjLayer.Visibility = Visibility.Collapsed;
            ScrollToLastButton.Visibility = Visibility.Collapsed;
            OnCandles(true);
            return;
        }
        Chart.SetOptions(_vm.Options);
        if (!_wired)
        {
            Chart.ObjectSettingsRequested += OnObjectSettings; Chart.IndicatorAction += OnIndicatorAction; Chart.ClusterViewChanged += () => { if (_vm is not null) _vm.ClusterViewActive = Chart.ClusterViewActive; };
            Chart.DrawingSelectionChanged += UpdateObjBar; Chart.DrawingSettingsRequested += id => OpenDrawingSettings(null);
            Chart.OlderRequested += () => _vm?.RequestOlder();
            Chart.OlderAvailable = () => _vm?.CanLoadOlder == true;
            _wired = true;
        }
        WireChartMenu();   // menu PPM wykresu (e7h)
        DrawBarHost.Visibility = Visibility.Collapsed;   // pasek rysunków jest jeden dla całego okna (MainShell / odpięte okno)
        PushDrawings();
        Chart.SetDrawTool(_vm.DrawTool);
        _hub = _vm.Owner?.Trading;
        Chart.SetTrading(_hub);
        if (_hub is not null) _hub.ShowTradeRequested += OnShowTrade;
        UpdateFootprint();
        OnCandles(true);
    }

    private void OnOptions() { if (_vm is not null) Chart.SetOptions(_vm.Options); }

    private void OnChartSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (_vm.IsTpo) { TpoSettingsWindow.Open(_vm, Window.GetWindow(this)); return; }
        ChartSettingsWindow.Open(_vm, Window.GetWindow(this));
    }

    // ───────────────────────── panel TPO Chart ─────────────────────────
    private TpoChartView? _tpoView;
    private Popup? _tpoPopup;
    internal TpoChartView? Tpo => _tpoView;

    private void OnTpoChanged(bool recalc) => _tpoView?.SettingsChanged(recalc);

    private void OnTpoAggClick(object sender, RoutedEventArgs e) => OpenTpoQuick("aggregation");
    private void OnTpoStyleClick(object sender, RoutedEventArgs e) => OpenTpoQuick("style");
    private void OnTpoVolumeClick(object sender, RoutedEventArgs e) => OpenTpoQuick("volume");
    private void OnTpoStatsClick(object sender, RoutedEventArgs e) { if (_vm?.Tpo is { } s) { s.ShowStats = !s.ShowStats; _vm.TpoStyleChanged(); } }

    /// <summary>Okienko AGGREGATION / STYLE pod przyciskiem paska (§7.1.3).</summary>
    internal FrameworkElement? OpenTpoQuick(string kind)
    {
        if (_vm is null || !_vm.IsTpo) return null;
        FrameworkElement anchor = kind == "style" ? TpoStyleButton : kind == "volume" ? TpoVolumeButton : TpoAggButton;
        var card = TpoQuickViews.Build(_vm, kind, () => { if (_tpoPopup is not null) _tpoPopup.IsOpen = false; }, () => TpoSettingsWindow.Open(_vm, Window.GetWindow(this)));
        if (NoPopups) return card;
        _tpoPopup ??= NewPopup(anchor, PlacementMode.Bottom);
        _tpoPopup.IsOpen = false;
        _tpoPopup.PlacementTarget = anchor; _tpoPopup.VerticalOffset = 6;
        _tpoPopup.Child = card;
        _tpoPopup.IsOpen = true;
        return card;
    }

    private void OnOlderFinished() => Chart.OlderFinished();

    private void OnCandles(bool reset)
    {
        if (_vm is null) return;
        if (_vm.IsTpo) { _tpoView?.SetData(_vm.Candles, _vm.CandleCount, reset); return; }
        if (reset) UpdateFootprint();   // nowy symbol/silnik: źródło footprintu mogło się zmienić
        Chart.SetData(_vm.Candles, _vm.CandleCount, _vm.Interval, _vm.Mode, _vm.Instrument.UiName, reset, _vm.VtPrepended);
    }

    private void UpdateFootprint()
    {
        if (_vm is null || _vm.IsTpo) return;
        Chart.VtBuilder = () => _vm?.TickBuilder;
        Chart.SetFootprint(_vm.Feed, _vm.Footprint, _vm.Engine, _vm.Instrument);
        UpdateTape();
        Chart.SetVa(_vm.Va, () => _vm.VaChanged(), _vm.DrawMode, () => _vm.ArmDraw(null));
        Chart.SetPanes(_vm.Indicators, _vm.M1, _vm.FirstTickSec, _vm.Engine, _vm.Instrument, () => _vm.IndicatorsChanged());
        PushDrawings();
    }

    // ───────────────────────── rysunki ─────────────────────────
    private Border? _objBar;
    private Popup? _drSetPopup;
    private (List<VdReplay.Core.Drawing.DrawingObject>? List, VdReplay.Core.Drawing.DrawingPrefs? Prefs, bool Hidden) _drPushed;

    /// <summary>Rysunki symbolu tego wykresu do wykresu — tylko gdy zmieniła się lista (inny symbol), ustawienia albo „ukryj wszystkie”.</summary>
    private void PushDrawings(bool force = false)
    {
        if (_vm is null) return;
        var key = (_vm.Drawings, _vm.DrawingPrefs, _vm.DrawingsHidden);
        if (!force && ReferenceEquals(key.Item1, _drPushed.List) && ReferenceEquals(key.Item2, _drPushed.Prefs) && key.Item3 == _drPushed.Hidden) return;
        _drPushed = key;
        Chart.NextIdHint = () => _vm?.DrawingSet.NextId() ?? 1;
        Chart.SetDrawings(key.Item1, key.Item2, key.Item3, () => _vm?.DrawingsChanged(), () => _vm?.ArmTool(null));
    }

    private void OnDrawTool() { if (_vm is not null) Chart.SetDrawTool(_vm.DrawTool); }

    private void OnDrawingsRefresh()
    {
        if (_vm is null) return;
        if (ReferenceEquals(_vm.Drawings, _drPushed.List) && _vm.DrawingsHidden == _drPushed.Hidden) Chart.RefreshDrawings();
        else PushDrawings(true);
    }

    /// <summary>Pływający pasek przy zaznaczonym rysunku: budowany od nowa tylko przy zmianie obiektu (otwarte popupy koloru zostają), przesuwany za obiektem.</summary>
    private void UpdateObjBar()
    {
        var d = Chart.PrimaryDrawing;
        var b = d is null ? null : Chart.SelectionBounds();
        if (d is null || b is not { } r)
        {
            if (_objBar is not null) { ObjLayer.Children.Clear(); _objBar = null; }
            return;
        }
        if (_objBar is null || !Equals(_objBar.Tag, d.Id))
        {
            ObjLayer.Children.Clear();
            _objBar = DrawingViews.ObjectBar(d, Chart, anchor => OpenDrawingSettings(anchor));
            ObjLayer.Children.Add(_objBar);
        }
        _objBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = _objBar.DesiredSize.Width; var h = _objBar.DesiredSize.Height;
        var cw = Math.Max(0, Chart.ActualWidth - 76); var ch = Chart.ActualHeight;
        var x = Math.Clamp(r.Left + r.Width / 2 - w / 2, 6, Math.Max(6, cw - w - 6));
        var y = r.Top - h - (d.Tool == VdReplay.Core.Drawing.DrawingTools.PriceTargets ? 30 : 12);   // nad etykietą celu Price targets
        if (y < 6) y = Math.Min(r.Bottom + 12, Math.Max(6, ch - h - 30));
        Canvas.SetLeft(_objBar, Math.Round(x)); Canvas.SetTop(_objBar, Math.Round(y));
    }

    /// <summary>Okienko zębatka rysunku: pod przyciskiem zębatka paska obiektu, albo (Text zaraz po postawieniu) pod obiektem. Otwierane przy puszczeniu myszy.</summary>
    internal void OpenDrawingSettings(FrameworkElement? anchor)
    {
        if (_vm is null || Chart.PrimaryDrawing is not { } d) return;
        LastSettingsRequest = d.Id;
        if (NoPopups) return;
        _drSetPopup ??= new Popup { StaysOpen = false, AllowsTransparency = true };
        _drSetPopup.IsOpen = false;
        var card = DrawingViews.Settings(_vm, Chart, d, () => _drSetPopup.IsOpen = false);
        _drSetPopup.Child = card;
        if (anchor is not null) { _drSetPopup.PlacementTarget = anchor; _drSetPopup.Placement = PlacementMode.Bottom; _drSetPopup.HorizontalOffset = 0; _drSetPopup.VerticalOffset = 6; }
        else
        {
            var r = Chart.SelectionBounds() ?? new Rect(40, 40, 0, 0);
            _drSetPopup.PlacementTarget = Chart; _drSetPopup.Placement = PlacementMode.Relative;
            _drSetPopup.HorizontalOffset = Math.Max(0, r.Left); _drSetPopup.VerticalOffset = Math.Max(0, r.Bottom + 10);
        }
        _drSetPopup.IsOpen = true;
        if (card.Tag is TextBox box) Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Zrzuty (--snapshots): okienka rysunków nie otwierają się na ekranie; zapisywana jest tylko prośba (Id rysunku).</summary>
    internal static bool NoPopups;
    internal static int LastSettingsRequest;
    /// <summary>Wspólny pasek rysunków okna, w którym stoi karta.</summary>
    internal DrawingToolbar? DrawBar
    {
        get
        {
            DependencyObject? d = this;
            while (d is not null) { if (d is MainShell s) return s.DrawBar; if (d is IDrawBarHost h) return h.DrawBar; d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d); }
            return null;
        }
    }
    internal Border? ObjectBarView => _objBar;

    private TapePanel? _tapePanel;
    private PowerTablePanel? _powerPanel;
    private string _rightKey = "";

    /// <summary>Prawa kolumna wykresu: panel T&amp;S i/albo tabela Big trades (jeden pod drugim), zależnie od ustawień wykresu.</summary>
    private void UpdateTape()
    {
        if (_vm is null) return;
        var ts = _vm.Va.Ts.Enabled; var pt = _vm.Va.PowerTable && _vm.Va.PowerOn;
        var key = (ts ? "T" : "") + (pt ? "P" : "");
        if (key == _rightKey) return;
        _rightKey = key;
        if (key.Length == 0) { TsHost.Content = null; _tapePanel = null; _powerPanel = null; return; }
        var grid = new Grid();
        if (ts) { _tapePanel ??= new TapePanel(_vm, Chart); grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); Grid.SetRow(_tapePanel, grid.RowDefinitions.Count - 1); grid.Children.Add(_tapePanel); }
        else _tapePanel = null;
        if (pt) { _powerPanel ??= new PowerTablePanel(Chart); grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); Grid.SetRow(_powerPanel, grid.RowDefinitions.Count - 1); grid.Children.Add(_powerPanel); }
        else _powerPanel = null;
        TsHost.Content = grid;
    }

    internal TapePanel? Tape => _tapePanel;
    internal PowerTablePanel? PowerTable => _powerPanel;

    private System.Windows.Controls.Primitives.Popup? _objPopup;
    private bool _wired;

    /// <summary>Okno ustawień obiektu narysowanego na wykresie (dwuklik): Custom profile.</summary>
    private void OnObjectSettings(string group, Point at)
    {
        if (_vm is null) return;
        _objPopup ??= new System.Windows.Controls.Primitives.Popup { StaysOpen = false, AllowsTransparency = true, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative, PlacementTarget = Chart };
        var view = new VaToolSettingsView(_vm, group, quick: true);
        view.OnDeleted += () => _objPopup.IsOpen = false;
        _objPopup.IsOpen = false;
        _objPopup.Child = new Border
        {
            Style = (Style)FindResource("Card"), Background = (System.Windows.Media.Brush)FindResource("ControlBrush"), BorderBrush = (System.Windows.Media.Brush)FindResource("LineStrongBrush"),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560, Content = view },
        };
        _objPopup.HorizontalOffset = Math.Max(0, at.X - 40); _objPopup.VerticalOffset = Math.Max(0, at.Y - 20);
        _objPopup.IsOpen = true;
    }

    private void OnClusterViewClick(object sender, RoutedEventArgs e) => _vm?.ToggleClusterView();
    private void OnClusterViewRequested() => Chart.ToggleClusterView();
    private void OnToScrollLastClick(object sender, RoutedEventArgs e) => _vm?.ScrollToLast();
    private void OnScrollToLast() => Chart.ScrollToLast();

    private void OnVaClick(object sender, RoutedEventArgs e) => _vm?.SetVaToolbar(!_vm.VaToolbar);

    internal VaToolbarView VaToolbar => VaBar;

    private void OnIntervalRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChipItem { IsCustom: true } chip } && _vm is not null)
        {
            _vm.RemoveCustomInterval((VdReplay.Core.Charting.ChartInterval)chip.Value);
            e.Handled = true;
        }
    }

    private string _addUnit = "m";   // rodzaj świec w okienku „+”: m / h / D / V / T

    private void OnAddIntervalClick(object sender, RoutedEventArgs e)
    {
        AddBox.Text = "";
        AddError.Visibility = Visibility.Collapsed;
        SelectAddUnit(_addUnit);
        AddPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => AddBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Zrzut okienka „+” (--tour-shots): otwiera je z rodzajem i liczbą, zwraca zawartość do renderu.</summary>
    internal FrameworkElement ShowAddForShot(string unit, string number)
    {
        OnAddIntervalClick(this, new RoutedEventArgs());
        SelectAddUnit(unit); AddBox.Text = number;
        return (FrameworkElement)AddPopup.Child;
    }

    private void OnAddUnitClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string u }) SelectAddUnit(u);
        AddBox.Focus();
    }

    private void SelectAddUnit(string unit)
    {
        _addUnit = unit;
        foreach (var b in AddUnits.Children.OfType<Button>())
        {
            var on = b.Tag as string == unit;
            b.Foreground = (System.Windows.Media.Brush)FindResource(on ? "AccentBrush" : "TextSoftBrush");
            b.Background = on ? (System.Windows.Media.Brush)FindResource("LineStrongBrush") : System.Windows.Media.Brushes.Transparent;
        }
        AddHint.Text = unit switch
        {
            "m" => "Number of minutes per candle, e.g. 90.",
            "h" => "Number of hours per candle, e.g. 2.",
            "D" => "Number of days per candle, e.g. 2.",
            "V" => "Contracts traded per candle, e.g. 1000.",
            _ => "Trades (ticks) per candle, e.g. 500.",
        } + " Enter or Add.";
        AddError.Visibility = Visibility.Collapsed;
    }

    private void OnAddBoxTextInput(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsDigit);   // tylko liczba — rodzaj z przycisków

    private void OnAddConfirmClick(object sender, RoutedEventArgs e) => AddInterval();

    private void OnAddBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { AddPopup.IsOpen = false; e.Handled = true; return; }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddInterval();
    }

    private void AddInterval()
    {
        if (_vm is null) return;
        var n = AddBox.Text.Trim();
        var err = n.Length == 0 ? "Type a number." : _vm.AddCustomInterval(n + _addUnit);
        if (err is null) { AddPopup.IsOpen = false; return; }
        AddError.Text = err;
        AddError.Visibility = Visibility.Visible;
    }

    internal double BenchRender() => Chart.BenchRender();

    internal (double msPerFrame, int visible) BenchPan(int frames, double barW) => Chart.BenchPan(frames, barW);

    /// <summary>Crosshair na sztywno (zrzuty) — ułamki pola wykresu.</summary>
    public void SetFixedCrosshair(double fx, double fy) => Chart.SetFixedCrosshair(fx, fy);
    internal CandleChart Plot => Chart;
    internal FrameworkElement IndicatorsAnchor => IndicatorsButton;
}
