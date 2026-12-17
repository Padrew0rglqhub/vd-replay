using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VdReplay.App.Views;

/// <summary>
/// Górna listwa: logo (ekran sesji), kategorie paneli z okienkiem kafelków, Bind, ładowanie i komunikat, sesja i czas replaya,
/// lista workspace'ów, zegar, ustawienia, przyciski okna.
/// </summary>
public partial class TopBarView : UserControl
{
    public TopBarView()
    {
        InitializeComponent();
    }

    private Window? Host => Window.GetWindow(this);
    private ShellViewModel? Vm => DataContext as ShellViewModel;

    private void OnBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        var w = Host;
        if (w is null || e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2) ToggleMaximize(w);
        else w.DragMove();
    }

    private static void ToggleMaximize(Window w) =>
        w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnMinimize(object sender, RoutedEventArgs e) { if (Host is { } w) w.WindowState = WindowState.Minimized; }
    private void OnMaximize(object sender, RoutedEventArgs e) { if (Host is { } w) ToggleMaximize(w); }
    private void OnClose(object sender, RoutedEventArgs e) => Host?.Close();
    private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>Okno ustawień platformy (e7h) — ⚙ na pasku i dashboard → Platform settings.</summary>
    internal void OpenSettings(string? category = null) { if (Vm is { } vm) PlatformSettingsWindow.Open(Host, vm, category); }

    /// <summary>Help → Show tour: przewodnik od początku (również gdy był już pokazany).</summary>
    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = HelpButton, Placement = PlacementMode.Bottom };
        var tour = new MenuItem { Header = "Show tour" };
        tour.Click += (_, _) => (Host as MainWindow)?.StartTour();
        menu.Items.Add(tour);
        menu.IsOpen = true;
    }

    private void OnGetDataClick(object sender, RoutedEventArgs e) => GetDataWindow.Open(Window.GetWindow(this), Vm?.Chart.Instrument.UiName);

    /// <summary>Menu strefy czasu wykresu (ustawienia → General → Chart time zone): popularne strefy + „Other”: wszystkie strefy systemu (podmenu).</summary>
    internal static ContextMenu BuildTimeZoneMenu(ChartWorkspace ws)
    {
        var menu = new ContextMenu();
        var cur = VdReplay.Core.Charting.MarketTime.DisplayId;
        foreach (var (id, name) in VdReplay.Core.Charting.MarketTime.Popular)
        {
            var label = id is null ? $"System ({VdReplay.Core.Charting.MarketTime.LabelOf(TimeZoneInfo.Local)})" : name;
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = id == cur };
            var zid = id;
            mi.Click += (_, _) => ws.SetTimeZone(zid);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var other = new MenuItem { Header = "Other" };
        foreach (var z in TimeZoneInfo.GetSystemTimeZones())
        {
            var zid = z.Id;
            var mi = new MenuItem { Header = z.DisplayName, IsCheckable = true, IsChecked = zid == cur };
            mi.Click += (_, _) => ws.SetTimeZone(zid);
            other.Items.Add(mi);
        }
        menu.Items.Add(other);
        return menu;
    }

    private void OnMcpClick(object sender, MouseButtonEventArgs e) => AiSettingsWindow.Open(Window.GetWindow(this));   // znaczek MCP: od razu okno AI & MCP

    private void OnBindClick(object sender, RoutedEventArgs e) { if (Vm is { } vm) { vm.IsSessionScreen = false; BindBrush.Start(vm.Charts); } }

    // ───────────────────────── kategorie ─────────────────────────
    private void OnCategoryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string cat } b || Vm is not { } vm) return;
        OpenCategory(vm, cat, b);
    }

    /// <summary>Okienko kategorii pod przyciskiem (zwraca kartę — zrzuty).</summary>
    internal CategoryPopoverView OpenCategory(ShellViewModel vm, string category, FrameworkElement? anchor = null)
    {
        var card = new CategoryPopoverView(vm, PanelCatalog.Of(category), () => CategoryPopup.IsOpen = false);
        CategoryPopup.Child = card;
        CategoryPopup.PlacementTarget = anchor ?? AnalyticsButton;
        CategoryPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => card.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        return card;
    }

    // ───────────────────────── workspace'y ─────────────────────────
    private void OnWorkspaceClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        WorkspacePopup.Child = BuildWorkspaceList(vm.Workspaces, () => WorkspacePopup.IsOpen = false);
        WorkspacePopup.IsOpen = true;
    }

    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    /// <summary>Lista workspace'ów: klik = przełącz; Save as…, Rename…, Delete…</summary>
    internal static Border BuildWorkspaceList(WorkspaceList list, Action close)
    {
        var sp = new StackPanel { Width = 230 };
        sp.Children.Add(new TextBlock { Text = "WORKSPACES", Style = Res<Style>("SectionLabel"), Margin = new Thickness(10, 2, 0, 6) });
        Button Row(string text, bool accent, bool enabled, Action a, string? tip = null)
        {
            var b = new Button
            {
                Style = Res<Style>("GhostButton"), Width = double.NaN, Height = 28, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsEnabled = enabled, ToolTip = tip, Focusable = false,
                Content = new TextBlock { Text = text, FontSize = 12.5, Width = 196, Margin = new Thickness(10, 0, 10, 0), Foreground = Res<Brush>(accent ? "AccentBrush" : "TextBrush"), FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            if (!enabled) b.Opacity = 0.45;
            b.Click += (_, _) => { close(); a(); };
            sp.Children.Add(b);
            return b;
        }
        foreach (var it in list.Items) { var name = it.Name; Row(name, it.IsActive, true, () => _ = list.SwitchAsync(name), it.IsActive ? "Current workspace (saves itself)" : "Switch to this workspace"); }
        sp.Children.Add(new Border { Height = 1, Background = Res<Brush>("LineBrush"), Margin = new Thickness(4, 6, 4, 6) });
        Row("Save as…", false, list.Enabled, list.SaveAs, "Save the current layout as a new workspace");
        Row("Rename…", false, list.Enabled, list.Rename);
        Row("Delete…", false, list.CanDelete, list.Delete, list.CanDelete ? null : "The last workspace cannot be deleted");
        var card = new Border { Style = Res<Style>("Card"), Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), Padding = new Thickness(6, 8, 6, 8), Child = sp };
        return card;
    }
}

/// <summary>Panel na kafelku okienka kategorii: nazwa, ikona, akcja (null = jeszcze nie zrobione, kafelek wyszarzony).</summary>
internal sealed record PanelTile(string Title, string Icon, Func<ChartWorkspace, bool>? Open);

/// <summary>Kategorie górnej listwy i ich panele (Analytics / Trading / Informational).</summary>
internal static class PanelCatalog
{
    public static readonly string[] Categories = ["Analytics", "Trading", "Informational"];

    public static PanelTile[] Of(string category) => category switch
    {
        "Analytics" =>
        [
            new("Chart", "IconCandles", ws => ws.AddChart() is not null),
            new("TPO Chart", "IconTpo", ws => ws.AddTpoChart() is not null),
            new("DOM Surface", "IconDomSurface", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindDomSurface) is not null),
            new("Watchlist", "IconWatchlist", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindWatchlist) is not null),
            new("Time & Sales", "IconTape", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindTimeSales) is not null),
            new("AI assistant", "IconAiChat", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindAiAssistant) is not null),
        ],
        "Trading" => [new("DOM trader", "IconDom", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindDom) is not null), new("Trade panel", "IconTrade", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindTradePanel) is not null)],
        _ =>
        [
            new("Account overview", "IconAccount", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindAccount) is not null),
            new("Account performance", "IconPerformance", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindPerformance) is not null),
            new("News", "IconNews", ws => ws.AddExtra(VdReplay.Core.Replay.PanelSpec.KindNews) is not null),
        ],
    };
}

/// <summary>
/// Okienko kategorii (pod przyciskiem na górnej listwie): karta z kafelkami 96×80 (ikona + nazwa). Klik w kafelek otwiera panel i zamyka okienko;
/// Esc i klik poza okienkiem też je zamykają. Panele jeszcze niezrobione są wyszarzone („Not implemented yet”).
/// </summary>
internal sealed class CategoryPopoverView : Border
{
    private const double TileW = 96, TileH = 80, Gap = 4;
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    public CategoryPopoverView(ShellViewModel vm, PanelTile[] tiles, Action close)
    {
        Background = Res<Brush>("PanelBrush");
        BorderBrush = Res<Brush>("LineStrongBrush");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(8);
        Focusable = true;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; close(); } };
        var wrap = new WrapPanel { Width = Math.Min(5, tiles.Length) * (TileW + 2 * Gap) };
        foreach (var t in tiles) wrap.Children.Add(Tile(vm, t, close));
        Child = wrap;
    }

    private static Button Tile(ShellViewModel vm, PanelTile t, Action close)
    {
        var enabled = t.Open is not null;
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new Theme.Icon { Data = Res<Geometry>(t.Icon), Width = 24, Height = 24, Foreground = Res<Brush>(enabled ? "AccentBrush" : "MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(new TextBlock { Text = t.Title, FontSize = 12, Margin = new Thickness(4, 8, 4, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Res<Brush>(enabled ? "TextBrush" : "MutedBrush") });
        var b = new Button
        {
            Style = Res<Style>("GhostButton"), Width = TileW, Height = TileH, Margin = new Thickness(Gap), Focusable = false, Content = stack,
            Background = Res<Brush>("ControlBrush"), ToolTip = enabled ? "Open " + t.Title : "Not implemented yet",
        };
        ToolTipService.SetShowOnDisabled(b, true);
        if (!enabled) { b.Opacity = 0.45; b.Cursor = Cursors.Arrow; }
        b.Click += (_, _) =>
        {
            if (t.Open is null) return;
            close();
            vm.IsSessionScreen = false;
            if (!vm.Charts.CanAddPanel) { Toast.Show(vm.Charts.LimitText); return; }
            t.Open(vm.Charts);
        };
        return b;
    }
}
