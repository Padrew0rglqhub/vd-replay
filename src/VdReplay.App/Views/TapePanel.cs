using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Prawy panel T&amp;S na wykresie (VA, §3.10.7): BAR SELECT, kolumny T (czas), Last, Size, Aggressor, Ticks, stopka „Count: N”. Po włączeniu BAR SELECT klik świecy ładuje taśmę tej świecy
/// (suma Size = Volume świecy); w replayu otwarta świeca ma taśmę tylko do T i odświeża się sama.
/// </summary>
public sealed class TapePanel : UserControl
{
    public const double PanelWidth = 300;

    private sealed record Item(string T, string Last, string Size, string Aggr, string Ticks, Brush Fg);

    private readonly ChartViewModel _vm;
    private readonly CandleChart _chart;
    private readonly ListBox _list = new();
    private readonly TextBlock _msg = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _footer = new() { Margin = new Thickness(10, 6, 10, 6) };
    private readonly Button _barSelect;
    private readonly ChipItem _barItem = new("BAR SELECT", "BAR SELECT");
    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private (long Start, long End)? _sel;
    private FootprintStore? _store;

    public TapePanel(ChartViewModel vm, CandleChart chart)
    {
        _vm = vm; _chart = chart;
        Width = PanelWidth;
        Foreground = R<Brush>("TextBrush"); FontFamily = R<FontFamily>("UiFont"); FontSize = 11.5;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new DockPanel { Margin = new Thickness(10, 8, 8, 6) };
        head.Children.Add(new TextBlock { Text = "TAPE", FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = R<Brush>("TextSoftBrush"), VerticalAlignment = VerticalAlignment.Center });
        _barSelect = new Button { Style = R<Style>("ChipButton"), Content = "BAR SELECT", DataContext = _barItem, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Click a candle to load its trades" };
        _barSelect.Click += (_, _) => { _vm.Va.Ts.BarSelect = !_vm.Va.Ts.BarSelect; _vm.VaChanged(); ApplyMode(); };
        DockPanel.SetDock(_barSelect, Dock.Right);
        head.Children.Insert(0, _barSelect);
        Grid.SetRow(head, 0); root.Children.Add(head);

        var cols = Columns();
        cols.Margin = new Thickness(10, 0, 18, 5);
        foreach (var (c, name) in cols.Children.OfType<TextBlock>().Zip(new[] { "T", "Last", "Size", "Aggressor", "Ticks" })) { c.Text = name; c.Foreground = R<Brush>("MutedBrush"); c.FontSize = 10.5; }
        var colsBox = new Border { BorderBrush = R<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Child = cols };
        Grid.SetRow(colsBox, 1); root.Children.Add(colsBox);

        _list.BorderThickness = new Thickness(0); _list.Background = null; _list.Padding = new Thickness(10, 0, 6, 0);
        _list.ItemContainerStyle = ItemStyle();
        _list.ItemTemplate = (DataTemplate)XamlReader.Parse(
            """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Border Height="19" BorderBrush="{DynamicResource LineBrush}" BorderThickness="0,0,0,1">
                <Grid Typography.NumeralAlignment="Tabular">
                  <Grid.ColumnDefinitions><ColumnDefinition Width="80"/><ColumnDefinition Width="62"/><ColumnDefinition Width="34"/><ColumnDefinition Width="62"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                  <TextBlock Text="{Binding T}" Foreground="{DynamicResource MutedBrush}" VerticalAlignment="Center"/>
                  <TextBlock Grid.Column="1" Text="{Binding Last}" Foreground="{Binding Fg}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="2" Text="{Binding Size}" Foreground="{Binding Fg}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="3" Text="{Binding Aggr}" Foreground="{Binding Fg}" VerticalAlignment="Center" Margin="12,0,0,0"/>
                  <TextBlock Grid.Column="4" Text="{Binding Ticks}" Foreground="{DynamicResource MutedBrush}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                </Grid>
              </Border>
            </DataTemplate>
            """);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        var body = new Grid();
        body.Children.Add(_list);
        _msg.Foreground = R<Brush>("MutedBrush"); _msg.IsHitTestVisible = false;
        body.Children.Add(_msg);
        Grid.SetRow(body, 2); root.Children.Add(body);

        _footer.Foreground = R<Brush>("TextSoftBrush");
        Grid.SetRow(_footer, 3); root.Children.Add(new Border { BorderBrush = R<Brush>("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = _footer });
        Grid.SetRow(root.Children[^1], 3);

        Content = new Border { Background = R<Brush>("PanelBrush"), BorderBrush = R<Brush>("LineBrush"), BorderThickness = new Thickness(1, 0, 0, 0), Child = root };
        _live.Tick += (_, _) => Reload();
        Hook();
        Loaded += (_, _) => Hook();      // karta wykresu przeniesiona między oknami: panel wraca do pracy
        Unloaded += (_, _) => Unhook();
        ZoneWatch.On(this, Reload);
    }

    private bool _hooked;

    private void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        _chart.BarSelected += OnBarSelected;
        _store = _vm.Tape?.Store; if (_store is not null) _store.TicksReady += OnTicks;
        ApplyMode(); Reload();
    }

    private void Unhook()
    {
        if (!_hooked) return;
        _hooked = false;
        _live.Stop();
        if (_store is not null) _store.TicksReady -= OnTicks;
        _chart.BarSelected -= OnBarSelected; _chart.BarSelectOn = false; _chart.SelectedBar = -1;
    }

    private static T R<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private static Grid Columns()
    {
        var g = new Grid();
        foreach (var w in new[] { 80.0, 62, 34, 62 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 5; i++)
        {
            // nagłówki wyrównane jak kolumny: liczby do prawej, agresor od lewej
            var t = new TextBlock { HorizontalAlignment = i is 1 or 2 or 4 ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = i == 3 ? new Thickness(12, 0, 0, 0) : new Thickness(0) };
            Grid.SetColumn(t, i); g.Children.Add(t);
        }
        return g;
    }

    private static Style ItemStyle()
    {
        var st = new Style(typeof(ListBoxItem));
        st.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        st.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        st.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        st.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }));
        return st;
    }

    private void ApplyMode()
    {
        _barItem.IsSelected = _vm.Va.Ts.BarSelect;
        _chart.BarSelectOn = _vm.Va.Ts.BarSelect;
        if (_sel is null) { Show(null, "History tape\nClick on chart to see history"); }
    }

    /// <summary>Wybrano świecę: [start, end) w sekundach UTC.</summary>
    private void OnBarSelected(long start, long end) { _sel = (start, end); Reload(); }

    private void OnTicks(string _) => Dispatcher.BeginInvoke(new Action(Reload), DispatcherPriority.Background);

    private void Reload()
    {
        if (_sel is not { } s) return;
        var reader = _vm.Tape;
        if (reader is null) { Show(null, "No data\nSpecified time range does contain data"); return; }
        var live = _vm.Engine is { } e && s.End > e.CursorUs / 1_000_000L;     // świeca otwarta w replayu: taśma rośnie z kursorem
        if (live && !_live.IsEnabled) _live.Start(); else if (!live) _live.Stop();
        var t = reader.Get(s.Start, s.End, _vm.Engine, out var pending);
        if (pending) { Show(null, "Loading history…"); return; }
        if (t is null || t.Count == 0) { Show(null, "No data\nSpecified time range does contain data"); return; }
        Show(t, null);
    }

    private void Show(TapeResult? t, string? message)
    {
        _msg.Text = message ?? ""; _msg.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        if (t is null)
        {
            _list.ItemsSource = null;
            _footer.Text = message is "Loading history…" ? "Loading…" : "Count: 0";
            return;
        }
        var tick = _vm.Instrument.TickSize;
        var up = R<Brush>("AccentBrush"); var dn = R<Brush>("DangerBrush"); var neutral = R<Brush>("TextSoftBrush");   // sprzedaż ciepłym kolorem jak w T&S klonu (szary ginął)
        var items = new List<Item>(t.Rows.Length);
        for (var i = t.Rows.Length - 1; i >= 0; i--)           // najnowsze na górze
        {
            var r = t.Rows[i];
            var ts = MarketTime.Epoch.AddTicks(r.TimeUs * 10).ToUniversalTime();
            var wa = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ts, DateTimeKind.Utc), MarketTime.Display);
            var aggr = r.Aggressor == VdReplay.Core.Data.TickDay.AggrBuy ? "Buy" : r.Aggressor == VdReplay.Core.Data.TickDay.AggrSell ? "Sell" : "-";
            items.Add(new Item(wa.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), r.Price.ToString(tick < 0.5 ? "N2" : "N1", CultureInfo.InvariantCulture).Replace(',', ' '),
                               r.Size.ToString(CultureInfo.InvariantCulture), aggr, r.Ticks.ToString(CultureInfo.InvariantCulture),
                               r.Aggressor == VdReplay.Core.Data.TickDay.AggrBuy ? up : r.Aggressor == VdReplay.Core.Data.TickDay.AggrSell ? dn : neutral));
        }
        _list.ItemsSource = items;
        _footer.Text = $"Count: {t.Count:N0}".Replace(',', ' ') + $"   Total: {t.TotalSize:N0}".Replace(',', ' ') + (t.Truncated ? $"   (last {t.Rows.Length:N0} shown)" : "");
    }

    // ───────────────────────── zrzuty i kontrola z kodu ─────────────────────────
    internal string FooterText => _footer.Text;
    internal int ShownRows => (_list.ItemsSource as List<Item>)?.Count ?? 0;
    internal string MessageText => _msg.Visibility == Visibility.Visible ? _msg.Text : "";
}
