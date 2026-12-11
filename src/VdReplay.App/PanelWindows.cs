using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using VdReplay.App.Views;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>
/// Odpięte okno Windows z oknem panelu (pojedynczy panel, Group albo Bind w całości): listwa (tytuł, czas replaya, powrót, min/max/zamknij)
/// i ramka panelu. Ten sam styl co główne okno; klawisze replaya działają także tutaj.
/// </summary>
public sealed class PanelWindow : Window, IDrawBarHost
{
    private readonly ChartWorkspace _ws;
    private readonly ReplayViewModel _replay;
    private readonly Border _host = new() { Margin = new Thickness(4, 0, 8, 8) };
    private readonly ContentControl _barHost = new() { Margin = new Thickness(4, 0, 0, 8), IsTabStop = false };
    private DrawingToolbar? _bar;
    /// <summary>Pasek rysunków tego okna (rysuje na aktywnym panelu, jeśli stoi w tym oknie, inaczej na pierwszym wykresie okna).</summary>
    DrawingToolbar? IDrawBarHost.DrawBar => _bar;
    private readonly TextBlock _title = new() { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
    private readonly TextBlock _time = new() { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
    private readonly Theme.Icon _maxIcon = new() { Width = 18, Height = 18 };

    public PanelNode Node { get; private set; }
    internal PanelFrame? Frame { get; private set; }

    public PanelWindow(ChartWorkspace ws, PanelNode node, ReplayViewModel replay)
    {
        _ws = ws; _replay = replay; Node = node;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        MinWidth = 420; MinHeight = 300;
        Background = Res<System.Windows.Media.Brush>("BackBrush");
        Foreground = Res<System.Windows.Media.Brush>("TextBrush");
        FontFamily = Res<System.Windows.Media.FontFamily>("UiFont");
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        MaximizeFix.Attach(this);
        _title.Foreground = _time.Foreground = Res<System.Windows.Media.Brush>("TextSoftBrush");
        _time.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        Content = BuildChrome();
        Rebuild(node);
        _time.Text = ws.TimeText;
        ws.PropertyChanged += OnWs;
        ws.ActiveChanged += Retarget; ws.ActivePanelChanged += Retarget;
        Closed += (_, _) => { ws.PropertyChanged -= OnWs; ws.ActiveChanged -= Retarget; ws.ActivePanelChanged -= Retarget; };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.FocusedElement is TextBox) return;
            if (CandleChart.DragKey(e.Key)) { e.Handled = true; return; }   // strzałki w trakcie przeciągania rysunku
            var chart = _ws.Active;
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat && chart.FootprintEnabled) { chart.ToggleClusterView(); e.Handled = true; return; }
            if (e.Key == Key.End && Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat) { chart.ScrollToLast(); e.Handled = true; return; }
            if (_replay.HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, e.IsRepeat)) e.Handled = true;
        };
        PreviewKeyUp += (_, e) => { if (_replay.HandleKeyUp(e.Key == Key.System ? e.SystemKey : e.Key)) e.Handled = true; };
        Deactivated += (_, _) => _replay.EndHold();
    }

    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    private void OnWs(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChartWorkspace.TimeText)) _time.Text = _ws.TimeText;
    }

    private Grid BuildChrome()
    {
        var root = new Grid { Background = Res<System.Windows.Media.Brush>("BackBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Background = Res<System.Windows.Media.Brush>("BackBrush") };
        bar.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) { try { DragMove(); } catch (InvalidOperationException) { } } };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_title);
        Grid.SetColumn(_time, 1); bar.Children.Add(_time);
        var caps = new StackPanel { Orientation = Orientation.Horizontal };
        Button Cap(string icon, string tip, Action a, bool close = false, Theme.Icon? ic = null)
        {
            var b = new Button { Style = Res<Style>(close ? "CaptionCloseButton" : "CaptionButton"), ToolTip = tip, Content = ic ?? new Theme.Icon { Data = Res<System.Windows.Media.Geometry>(icon), Width = 18, Height = 18 } };
            b.Click += (_, _) => a();
            caps.Children.Add(b);
            return b;
        }
        Cap("IconDock", "Return to the workspace", () => _ws.Pin(Node));
        Cap("IconMinimize", "Minimize", () => WindowState = WindowState.Minimized);
        _maxIcon.Data = Res<System.Windows.Media.Geometry>("IconMaximize");
        Cap("", "Maximize", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, ic: _maxIcon);
        Cap("IconClose", "Close (the panel returns to the workspace)", Close, close: true);
        Grid.SetColumn(caps, 2); bar.Children.Add(caps);
        root.Children.Add(bar);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(_barHost);
        Grid.SetColumn(_host, 1); body.Children.Add(_host);
        Grid.SetRow(body, 1); root.Children.Add(body);
        return root;
    }

    /// <summary>Przebudowa po zmianie układu (np. zakładka, Bind, nowy tytuł).</summary>
    internal void Rebuild(PanelNode node)
    {
        Node = node;
        Frame?.Release();
        _host.Child = null;
        Frame = new PanelFrame(_ws, node, null, inWindow: true);
        _host.Child = Frame;
        var t = string.Join(" + ", node.PanelIds().Select(_ws.TitleOf));
        _title.Text = t; Title = "VD Replay · " + t;
        Retarget();
    }

    private void Retarget()
    {
        var charts = Node.PanelIds().Select(_ws.ChartOf).OfType<ChartViewModel>().Where(c => c.IsCandleChart).ToList();
        var target = MainShell.DrawTarget(_ws) is { } a && charts.Contains(a) ? a : _ws.ActivePanel is PanelViewModel p && Node.PanelIds().Contains(p.Id) ? null : charts.FirstOrDefault();
        if (_bar is null)
        {
            if (charts.FirstOrDefault() is not { } first) return;
            _bar = new DrawingToolbar(first);
            _barHost.Content = _bar;
        }
        _bar.SetTarget(target);
    }

    internal void OnStateChanged() => _maxIcon.Data = Res<System.Windows.Media.Geometry>(WindowState == WindowState.Maximized ? "IconRestore" : "IconMaximize");
}

/// <summary>
/// Otwiera i zamyka odpięte okna zgodnie z <see cref="ChartWorkspace.Windows"/>; pamięta pozycję, rozmiar i monitor (jeśli monitora już nie ma —
/// okno ląduje na głównym). Zamknięcie okna przez użytkownika = panel wraca do obszaru roboczego.
/// </summary>
public sealed class PanelWindowManager
{
    private readonly Window _main;
    private readonly ChartWorkspace _ws;
    private readonly ReplayViewModel _replay;
    private readonly Dictionary<PanelNode, PanelWindow> _windows = [];
    private readonly DispatcherTimer _debounce;
    private bool _closingByCode, _shuttingDown;

    public PanelWindowManager(Window main, ChartWorkspace ws, ReplayViewModel replay)
    {
        _main = main; _ws = ws; _replay = replay;
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); _ws.GeometryChanged(); }, Dispatcher.CurrentDispatcher);
        _debounce.Stop();
        ws.LayoutChanged += Sync;
    }

    public IReadOnlyCollection<PanelWindow> Windows => _windows.Values;

    /// <summary>Otwiera okna dla odpiętych okien modelu, przebudowuje istniejące, zamyka te, których już nie ma.</summary>
    public void Sync()
    {
        var want = _ws.Windows.Where(w => w.Detached).ToList();
        foreach (var n in _windows.Keys.Where(n => !want.Contains(n)).ToList()) Close(n);
        foreach (var n in want)
        {
            if (_windows.TryGetValue(n, out var w)) w.Rebuild(n);
            else Open(n);
        }
    }

    private void Open(PanelNode n)
    {
        var w = new PanelWindow(_ws, n, _replay) { WindowStartupLocation = WindowStartupLocation.Manual };
        Place(w, n);
        w.StateChanged += (_, _) => { w.OnStateChanged(); Remember(w); };
        w.LocationChanged += (_, _) => Remember(w);
        w.SizeChanged += (_, _) => Remember(w);
        w.Closing += (_, _) => OnClosing(w);
        _windows[n] = w;
        w.Show();
        w.OnStateChanged();
    }

    private void Place(PanelWindow w, PanelNode n)
    {
        var width = Math.Max(n.WinWidth ?? 960, w.MinWidth); var height = Math.Max(n.WinHeight ?? 620, w.MinHeight);
        double left, top;
        if (n.WinLeft is { } l && n.WinTop is { } t) { left = l; top = t; }
        else
        {
            var k = _windows.Count + 1;   // kolejne okna z przesunięciem względem głównego
            left = _main.Left + 60 * k; top = _main.Top + 60 * k;
        }
        var vs = new Area(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var wa = SystemParameters.WorkArea;
        var area = WindowPlacement.EnsureVisible(new Area(left, top, width, height), [vs], new Area(wa.Left, wa.Top, wa.Width, wa.Height));
        w.Left = area.Left; w.Top = area.Top; w.Width = area.Width; w.Height = area.Height;
        if (n.WinMaximized) w.WindowState = WindowState.Maximized;
    }

    /// <summary>Zapamiętuje geometrię okna w modelu (przy maksymalizacji — rozmiar sprzed niej) i zleca zapis.</summary>
    private void Remember(PanelWindow w)
    {
        if (_shuttingDown || w.WindowState == WindowState.Minimized) return;
        var n = w.Node;
        var max = w.WindowState == WindowState.Maximized;
        var b = max ? w.RestoreBounds : new Rect(w.Left, w.Top, w.Width, w.Height);
        if (b.IsEmpty) return;
        n.WinLeft = b.Left; n.WinTop = b.Top; n.WinWidth = b.Width; n.WinHeight = b.Height; n.WinMaximized = max;
        _debounce.Stop(); _debounce.Start();
    }

    private void OnClosing(PanelWindow w)
    {
        _windows.Remove(w.Node);
        w.Frame?.Release();
        if (_closingByCode || _shuttingDown) return;
        // zamknięcie przez użytkownika: okno wraca do obszaru roboczego
        Remember(w);
        var n = w.Node;
        w.Dispatcher.BeginInvoke(() => _ws.Pin(n));
    }

    private void Close(PanelNode n)
    {
        if (!_windows.Remove(n, out var w)) return;
        _closingByCode = true;
        try { w.Close(); } finally { _closingByCode = false; }
    }

    /// <summary>Zamknięcie aplikacji: okna zamykają się bez zmiany układu (stan jest już zapisany).</summary>
    public void Shutdown()
    {
        _shuttingDown = true;
        foreach (var w in _windows.Values.ToList()) w.Close();
        _windows.Clear();
    }
}
