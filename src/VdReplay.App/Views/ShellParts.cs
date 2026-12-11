using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VdReplay.App.Views;

/// <summary>
/// Chowany pasek historii trade'ów przy dolnej krawędzi: zwinięty — wąski pasek „Trade history strzałka w górę”; rozwinięty — panel o zapamiętanej wysokości
/// (górną krawędź można przeciągać). Treść: <see cref="TradeHistoryTable"/> (zamknięte trade'y sesji + otwarte pozycje i zlecenia). DataContext = <see cref="ShellViewModel"/>.
/// </summary>
public sealed class TradeHistoryBar : Border
{
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private readonly Grid _body = new();
    private readonly TradeHistoryTable _table = new();
    private readonly TextBlock _label = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    private readonly Theme.Icon _chev = new() { Width = 14, Height = 14 };

    public TradeHistoryBar()
    {
        Background = Res<Brush>("BackBrush");
        BorderBrush = Res<Brush>("LineBrush");
        BorderThickness = new Thickness(0, 1, 0, 0);
        var root = new DockPanel();
        // uchwyt zmiany wysokości (tylko rozwinięty)
        var grip = new Thumb { Height = 5, Cursor = Cursors.SizeNS, Opacity = 0, Focusable = false };
        grip.DragDelta += (_, e) => { if (DataContext is ShellViewModel vm) vm.HistoryHeight -= e.VerticalChange; };
        DockPanel.SetDock(grip, Dock.Top);
        root.Children.Add(grip);
        var head = new Button { Style = Res<Style>("GhostButton"), Width = double.NaN, Height = 22, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 0, 0, 2), Focusable = false, ToolTip = "Show / hide the trade history" };
        head.Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 10, 0), Children = { _chev, _label } };
        head.Click += (_, _) => { if (DataContext is ShellViewModel vm) vm.IsHistoryOpen = !vm.IsHistoryOpen; };
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        _body.Children.Add(new Border
        {
            Style = Res<Style>("Card"), Margin = new Thickness(8, 0, 8, 8), Background = Res<Brush>("PanelBrush"),
            Child = _table,
        });
        root.Children.Add(_body);
        Child = root;
        _label.Text = "Trade history";
        _label.Foreground = Res<Brush>("TextSoftBrush");
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ShellViewModel o) o.PropertyChanged -= OnVm;
            if (e.NewValue is ShellViewModel n) n.PropertyChanged += OnVm;
            _table.Hub = (e.NewValue as ShellViewModel)?.Charts.Trading;
            Update();
        };
        void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(ShellViewModel.IsHistoryOpen) or nameof(ShellViewModel.HistoryHeight)) Update(); }
        root.Children[0].Visibility = Visibility.Collapsed;
    }

    private void Update()
    {
        var vm = DataContext as ShellViewModel;
        var open = vm?.IsHistoryOpen ?? false;
        _body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ((DockPanel)Child).Children[0].Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _chev.Data = Res<Geometry>(open ? "IconChevronDown" : "IconChevronUp");
        Height = open ? (vm?.HistoryHeight ?? 180) : double.NaN;
    }
}

/// <summary>Krótki dymek nad dolną krawędzią (komunikaty <see cref="Toast"/>), znika po ok. 2,5 s.</summary>
public sealed class ToastHost : Border
{
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private readonly TextBlock _text = new() { FontSize = 12.5 };
    private readonly DispatcherTimer _hide;

    public ToastHost()
    {
        Style = Res<Style>("TipSurface");
        Child = _text;
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
        _hide = new DispatcherTimer(TimeSpan.FromSeconds(2.5), DispatcherPriority.Background, (_, _) => { _hide!.Stop(); Visibility = Visibility.Collapsed; }, Dispatcher.CurrentDispatcher);
        _hide.Stop();
        Loaded += (_, _) => Toast.Shown += OnShown;
        Unloaded += (_, _) => Toast.Shown -= OnShown;
    }

    private void OnShown(string text)
    {
        _text.Text = text;
        Visibility = Visibility.Visible;
        _hide.Stop(); _hide.Start();
    }

    /// <summary>Zrzuty: pokaż komunikat bez zdarzenia Loaded.</summary>
    internal void ShowNow(string text) { _text.Text = text; Visibility = Visibility.Visible; }
}
