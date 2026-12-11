using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>Akcje okna panelu wywoływane z nagłówka (karta wykresu, panel bez wykresu, Bind) — po Id panelu, bo okno może się przebudować.</summary>
internal static class PanelActions
{
    public static void Detach(ChartWorkspace ws, int id) { if (ws.TopOf(id) is { } t) ws.Detach(t); }
    public static void Pin(ChartWorkspace ws, int id) { if (ws.TopOf(id) is { } t) ws.Pin(t); }

    /// <summary>Maksymalizuj: w obszarze (ponowny klik przywraca); w odpiętym oknie — okno Windows.</summary>
    public static void Maximize(ChartWorkspace ws, int id, FrameworkElement from)
    {
        if (ws.TopOf(id) is not { } t) return;
        if (t.Detached) { if (Window.GetWindow(from) is { } w) w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; return; }
        ws.ToggleMaximize(t);
    }

    /// <summary>Zamknij: panel (z Groupy / Binda znika tylko on); całe okno Bind — z potwierdzeniem.</summary>
    public static void Close(ChartWorkspace ws, int id, bool wholeWindow)
    {
        if (ws.TopOf(id) is not { } t) return;
        if (wholeWindow && t.IsBind)
        {
            if (!ws.CanCloseWindow(t)) { Toast.Show("At least one chart has to stay open"); return; }
            if (ws.Confirm is { } confirm) confirm("Close Bind?", "All panels in this Bind will be closed.", "Close", () => ws.CloseWindow(t));
            else ws.CloseWindow(t);
            return;
        }
        if (ws.ChartOf(id) is { } c && !ws.CanRemove(c)) { Toast.Show("At least one chart has to stay open"); return; }
        ws.RemovePanel(id);
    }
}

/// <summary>Przyciski nagłówka okna (menu, odepnij / wróć, maksymalizuj, zamknij) dla paneli budowanych w kodzie.</summary>
internal static class PanelHeader
{
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    public static Button Button(string icon, string tip, Action<Button> click, double size = 16)
    {
        var b = new Button { Style = Res<Style>("GhostButton"), Width = 26, Height = 22, ToolTip = tip, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Content = new Theme.Icon { Data = Res<Geometry>(icon), Width = size, Height = size } };
        b.Click += (_, _) => click(b);
        return b;
    }

    public static StackPanel FrameButtons(ChartWorkspace ws, int id, bool wholeWindow)
    {
        var top = ws.TopOf(id);
        var detached = top?.Detached ?? false;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        if (detached) sp.Children.Add(Button("IconDock", "Return to the workspace", _ => PanelActions.Pin(ws, id)));
        else sp.Children.Add(Button("IconPopOut", "Open in a separate window", _ => PanelActions.Detach(ws, id)));
        sp.Children.Add(Button(top is { Maximized: true } ? "IconRestore" : "IconExpand", top is { Maximized: true } ? "Restore" : "Maximize", b => PanelActions.Maximize(ws, id, b)));
        sp.Children.Add(Button("IconClose", wholeWindow ? "Close Bind" : "Close", _ => PanelActions.Close(ws, id, wholeWindow)));
        return sp;
    }

    /// <summary>Nagłówek panelu bez wykresu: menu, tytuł (uchwyt przesuwania okna), przyciski okna.</summary>
    public static Grid Header(ChartWorkspace ws, int id, string title)
    {
        var g = new Grid { Height = 28, Tag = PanelFrame.HandleTag, Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var menu = Button("IconMenu", "Panel menu", b => PanelMenu.Show(ws, id, b));
        menu.Margin = new Thickness(4, 0, 0, 0);
        g.Children.Add(menu);
        var t = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Res<Brush>("TextSoftBrush") };
        Grid.SetColumn(t, 1); g.Children.Add(t);
        var btns = FrameButtons(ws, id, false);
        Grid.SetColumn(btns, 2); g.Children.Add(btns);
        return g;
    }
}

/// <summary>Menu menu panelu: Bind, Unbind, wyjęcie z zakładek, odpięcie, maksymalizacja, zamknięcie.</summary>
internal static class PanelMenu
{
    public static ContextMenu Build(ChartWorkspace ws, int id, FrameworkElement anchor)
    {
        var menu = new ContextMenu();
        var top = ws.TopOf(id);
        var (_, parent, _) = PanelLayout.Find(ws.Windows, id);
        MenuItem Item(string text, Action a, bool enabled = true) { var mi = new MenuItem { Header = text, IsEnabled = enabled }; mi.Click += (_, _) => a(); menu.Items.Add(mi); return mi; }
        if (top is null) return menu;
        if (!top.Detached) Item("Create bind", () => BindBrush.Start(ws, id));
        if (top.IsBind) Item("Unbind", () => ws.Unbind(top));
        if (parent is { IsGroup: true } && !top.Detached)
            Item("Take out of tabs", () =>
            {
                var r = top.IsBind ? PanelLayout.ChildRect(top.Rect, parent) : top.Rect;
                ws.Ungroup(id, new PRect(Math.Min(r.X + 0.03, 0.9), Math.Min(r.Y + 0.04, 0.9), Math.Max(0.2, r.W * 0.6), Math.Max(0.2, r.H * 0.6)));
            });
        menu.Items.Add(new Separator());
        if (top.Detached) Item("Return to the workspace", () => ws.Pin(top));
        else Item(top.IsBind ? "Open Bind in a separate window" : "Open in a separate window", () => ws.Detach(top));
        if (!top.Detached) Item(top.Maximized ? "Restore" : "Maximize", () => ws.ToggleMaximize(top));
        menu.Items.Add(new Separator());
        Item("Close panel", () => PanelActions.Close(ws, id, false));
        if (top.IsBind) Item("Close Bind…", () => PanelActions.Close(ws, id, true));
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        return menu;
    }

    public static void Show(ChartWorkspace ws, int id, FrameworkElement anchor) => Build(ws, id, anchor).IsOpen = true;
}

/// <summary>Krótki dymek na dole okna (np. „Paint over at least 2 panels”).</summary>
internal static class Toast
{
    /// <summary>Ostatni komunikat (zrzuty i testy).</summary>
    public static string Last { get; private set; } = "";
    public static event Action<string>? Shown;

    public static void Show(string text) { Last = text; Shown?.Invoke(text); }
}

/// <summary>Widoki paneli bez wykresu.</summary>
internal static class PanelViews
{
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    public static FrameworkElement For(PanelViewModel p) => p switch
    {
        WatchlistViewModel w => Watchlist(w),
        TradePanelViewModel t => Card(t, new TradePanelView(t.Owner.Trading, t)),
        DomViewModel d => Card(d, new DomPanelView(d.Owner.Trading, d)),
        DomSurfaceViewModel s => Card(s, new DomSurfaceView(s)),
        TimeSalesViewModel t => Card(t, new TimeSalesView(t)),
        AccountOverviewViewModel a => Card(a, new AccountOverviewView(a)),
        PerformanceViewModel perf => Card(perf, new PerformanceView(perf)),
        NewsViewModel news => Card(news, new NewsView(news)),
        AiAssistantViewModel ai => Card(ai, new AiAssistantView(ai)),
        _ => Placeholder(p),
    };

    private static Border Card(PanelViewModel p, UIElement body)
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(PanelHeader.Header(p.Owner, p.Id, p.Title));
        var line = new Border { Background = Res<Brush>("LineBrush") }; Grid.SetRow(line, 1); g.Children.Add(line);
        Grid.SetRow((FrameworkElement)body, 2); g.Children.Add(body);
        var style = new Style(typeof(Border), Res<Style>("Card"));
        var trig = new DataTrigger { Binding = new Binding(nameof(PanelViewModel.IsActive)), Value = true };
        trig.Setters.Add(new Setter(Border.BorderBrushProperty, Res<Brush>("AccentEdgeBrush")));
        style.Triggers.Add(trig);
        var card = new Border { Style = style, ClipToBounds = true, Child = g, DataContext = p };
        return card;
    }

    private static Border Placeholder(PanelViewModel p) =>
        Card(p, new TextBlock { Text = "Not implemented yet", Foreground = Res<Brush>("MutedBrush"), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });

    private static Border Watchlist(WatchlistViewModel w)
    {
        var rows = new StackPanel { Margin = new Thickness(6, 6, 6, 0) };
        var head = Row("SYMBOL", "LAST", "CHANGE", true);
        rows.Children.Add(head);
        var list = new ItemsControl { ItemsSource = w.Rows, Focusable = false };
        list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(WatchRowView)) };
        rows.Children.Add(list);
        var add = new Button { Style = Res<Style>("GhostButton"), Width = double.NaN, Height = 24, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 6, 0, 8), Padding = new Thickness(8, 0, 8, 0), Focusable = false,
            Content = new TextBlock { Text = "+ add symbol", FontSize = 12, Foreground = Res<Brush>("MutedBrush") }, ToolTip = "Add a symbol we have data for" };
        add.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = add, Placement = PlacementMode.Bottom };
            foreach (var s in w.Addable) { var mi = new MenuItem { Header = s }; var sym = s; mi.Click += (_, _) => w.Add(sym); menu.Items.Add(mi); }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "All symbols are on the list", IsEnabled = false });
            menu.IsOpen = true;
        };
        rows.Children.Add(add);
        return Card(w, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows });
    }

    internal static Grid Row(string a, string b, string c, bool header)
    {
        var g = new Grid { Height = header ? 22 : 28 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        TextBlock T(string s, int col, bool right) { var t = new TextBlock { Text = s, FontSize = header ? 10.5 : 12.5, FontWeight = header ? FontWeights.SemiBold : (col == 0 ? FontWeights.SemiBold : FontWeights.Normal), Foreground = Res<Brush>(header ? "MutedBrush" : "TextBrush"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(col == 0 ? 6 : 0, 0, col == 2 ? 6 : 8, 0) }; t.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular); Grid.SetColumn(t, col); g.Children.Add(t); return t; }
        T(a, 0, false); T(b, 1, true); T(c, 2, true);
        return g;
    }
}

/// <summary>Wiersz watchlisty (DataContext = <see cref="WatchRow"/>): klik = symbol aktywnego wykresu, prawy klik = usuń z listy.</summary>
internal sealed class WatchRowView : Border
{
    public WatchRowView()
    {
        CornerRadius = new CornerRadius(6);
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        var g = PanelViews.Row("", "", "", false);
        var cells = g.Children.OfType<TextBlock>().ToList();
        cells[0].SetBinding(TextBlock.TextProperty, nameof(WatchRow.Symbol));
        cells[1].SetBinding(TextBlock.TextProperty, nameof(WatchRow.Last));
        cells[2].SetBinding(TextBlock.TextProperty, nameof(WatchRow.Change));
        var down = new Style(typeof(TextBlock));
        down.Setters.Add(new Setter(TextBlock.ForegroundProperty, Application.Current.FindResource("AccentBrush")));
        var trig = new DataTrigger { Binding = new Binding(nameof(WatchRow.IsDown)), Value = true };
        trig.Setters.Add(new Setter(TextBlock.ForegroundProperty, Application.Current.FindResource("DownBrush")));
        down.Triggers.Add(trig);
        cells[2].Style = down; cells[2].ClearValue(TextBlock.ForegroundProperty);
        Child = g;
        MouseEnter += (_, _) => Background = (Brush)Application.Current.FindResource("HoverBrush");
        MouseLeave += (_, _) => Background = Brushes.Transparent;
        MouseLeftButtonUp += (_, _) => { if (DataContext is WatchRow r && FindList() is { } w) w.Pick(r); };
        MouseRightButtonUp += (_, e) =>
        {
            if (DataContext is not WatchRow r || FindList() is not { } w) return;
            var menu = new ContextMenu { PlacementTarget = this };
            var mi = new MenuItem { Header = "Remove " + r.Symbol }; mi.Click += (_, _) => w.RemoveRow(r);
            menu.Items.Add(mi); menu.IsOpen = true; e.Handled = true;
        };
    }

    private WatchlistViewModel? FindList()
    {
        DependencyObject? d = this;
        while (d is not null) { if (d is FrameworkElement { DataContext: WatchlistViewModel w }) return w; d = VisualTreeHelper.GetParent(d); }
        return null;
    }
}
