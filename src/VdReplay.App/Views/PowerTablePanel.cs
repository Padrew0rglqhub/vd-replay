using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using VdReplay.Core.Charting;

namespace VdReplay.App.Views;

/// <summary>Prawy panel z tabelą stref Big trades widocznego zakresu: Name, Start time, Total vol., Delta %, Basis ratio. Stan pusty: „No data to show — Please change the Big Trades settings”.</summary>
public sealed class PowerTablePanel : UserControl
{
    private sealed record Item(string Name, string Start, string Vol, string Delta, string Basis, Brush Fg);

    private readonly CandleChart _chart;
    private readonly ListBox _list = new();
    private readonly TextBlock _msg = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _footer = new() { Margin = new Thickness(10, 6, 10, 6) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string _sig = "";

    public PowerTablePanel(CandleChart chart)
    {
        _chart = chart;
        Width = TapePanel.PanelWidth;
        Foreground = R<Brush>("TextBrush"); FontFamily = R<FontFamily>("UiFont"); FontSize = 11.5;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new TextBlock { Text = "BIG TRADES", FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = R<Brush>("TextSoftBrush"), Margin = new Thickness(10, 10, 10, 8) };
        Grid.SetRow(head, 0); root.Children.Add(head);

        var cols = new Grid { Margin = new Thickness(10, 0, 14, 5) };
        foreach (var w in new[] { 44.0, 62, 62, 56 }) cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var names = new[] { "Name", "Start time", "Total vol.", "Delta %", "Basis ratio" };
        for (var i = 0; i < 5; i++) { var t = new TextBlock { Text = names[i], Foreground = R<Brush>("MutedBrush"), FontSize = 10.5, HorizontalAlignment = i >= 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left }; Grid.SetColumn(t, i); cols.Children.Add(t); }
        var colsBox = new Border { BorderBrush = R<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Child = cols };
        Grid.SetRow(colsBox, 1); root.Children.Add(colsBox);

        _list.BorderThickness = new Thickness(0); _list.Background = null; _list.Padding = new Thickness(10, 0, 6, 0);
        var st = new Style(typeof(ListBoxItem));
        st.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0))); st.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        st.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        st.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }));
        _list.ItemContainerStyle = st;
        _list.ItemTemplate = (DataTemplate)XamlReader.Parse(
            """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Border Height="19" BorderBrush="{DynamicResource LineBrush}" BorderThickness="0,0,0,1">
                <Grid Typography.NumeralAlignment="Tabular">
                  <Grid.ColumnDefinitions><ColumnDefinition Width="44"/><ColumnDefinition Width="62"/><ColumnDefinition Width="62"/><ColumnDefinition Width="56"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                  <TextBlock Text="{Binding Name}" Foreground="{DynamicResource MutedBrush}" VerticalAlignment="Center"/>
                  <TextBlock Grid.Column="1" Text="{Binding Start}" Foreground="{DynamicResource MutedBrush}" VerticalAlignment="Center"/>
                  <TextBlock Grid.Column="2" Text="{Binding Vol}" Foreground="{DynamicResource TextBrush}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="3" Text="{Binding Delta}" Foreground="{Binding Fg}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="4" Text="{Binding Basis}" Foreground="{DynamicResource TextSoftBrush}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                </Grid>
              </Border>
            </DataTemplate>
            """);
        var body = new Grid(); body.Children.Add(_list);
        _msg.Foreground = R<Brush>("MutedBrush"); _msg.IsHitTestVisible = false; body.Children.Add(_msg);
        Grid.SetRow(body, 2); root.Children.Add(body);
        _footer.Foreground = R<Brush>("TextSoftBrush");
        var foot = new Border { BorderBrush = R<Brush>("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = _footer };
        Grid.SetRow(foot, 3); root.Children.Add(foot);
        Content = new Border { Background = R<Brush>("PanelBrush"), BorderBrush = R<Brush>("LineBrush"), BorderThickness = new Thickness(1, 0, 0, 0), Child = root };

        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
        ZoneWatch.On(this, Refresh);
        Refresh();
    }

    private static T R<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    /// <summary>Odświeża tabelę ze stref ostatniej klatki wykresu (tylko gdy się zmieniły).</summary>
    internal void Refresh()
    {
        var zones = _chart.PowerZones;
        var sig = zones.Count + "|" + (zones.Count > 0 ? zones[^1].Z.StartUs + "|" + zones.Sum(z => z.Z.Volume) : "") + "|" + _chart.PowerTooWide;
        if (sig == _sig) return;
        _sig = sig;
        if (zones.Count == 0)
        {
            _list.ItemsSource = null; _msg.Visibility = Visibility.Visible;
            _msg.Text = _chart.PowerTooWide ? "Zoom in\nThe visible range is over 12 hours" : "No data to show\nPlease change the Big Trades settings";
            _footer.Text = "Count: 0";
            return;
        }
        _msg.Visibility = Visibility.Collapsed;
        var up = R<Brush>("AccentBrush"); var dn = R<Brush>("DangerBrush");
        var items = zones.OrderByDescending(z => z.Z.StartUs).Take(300).Select(z =>
        {
            var wa = MarketTime.ToDisplay(z.Z.StartUs / 1_000_000L);
            return new Item("BT #" + z.N, wa.ToString("HH:mm:ss", CultureInfo.InvariantCulture), z.Z.Volume.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' '),
                            z.Z.DeltaPercent.ToString("+0;-0;0", CultureInfo.InvariantCulture) + "%", z.Z.BasisRatio > 0 ? z.Z.BasisPercent.ToString("0", CultureInfo.InvariantCulture) + "%" : "-",
                            z.Z.DeltaPercent >= 0 ? up : dn);
        }).ToList();
        _list.ItemsSource = items;
        _footer.Text = "Count: " + zones.Count.ToString(CultureInfo.InvariantCulture);
    }

    internal int ShownRows => (_list.ItemsSource as List<Item>)?.Count ?? 0;
    internal string MessageText => _msg.Visibility == Visibility.Visible ? _msg.Text : "";
}
