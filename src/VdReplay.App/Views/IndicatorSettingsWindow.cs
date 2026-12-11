using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Ustawienia jednego wskaźnika: zakładki „Inputs” (parametry i kolory) i „Visibility” (interwały), na dole „Defaults” (reset / zapisz
/// jako domyślne), „Cancel” i „Ok”. Zmiany widać na wykresie od razu; Cancel (też ✕ i Esc) przywraca stan sprzed otwarcia okna.
/// </summary>
public sealed class IndicatorSettingsView : UserControl
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private readonly ChartViewModel _vm;
    private readonly string _id;
    private readonly IndicatorSettings _snapshot;
    private readonly ContentControl _body = new();
    private readonly Action<bool>? _close;
    private bool _visTab;
    private readonly SettingsKit _tabKit;

    /// <param name="close">Zamknięcie okna: true = zostaw zmiany (Ok), false = już przywrócone (Cancel); null = bez okna (zrzuty).</param>
    public IndicatorSettingsView(ChartViewModel vm, string id, Action<bool>? close)
    {
        _vm = vm; _id = id; _close = close;
        _snapshot = vm.Indicators.Clone();
        Foreground = Res<Brush>("TextBrush");
        FontFamily = Res<FontFamily>("UiFont");
        FontSize = 12.5;

        var root = new DockPanel();
        // zakładki
        _tabKit = new SettingsKit(new StackPanel(), () => { });
        var tabs = _tabKit.Segment(
            ("Inputs", () => !_visTab, () => { _visTab = false; Rebuild(); }),
            ("Visibility", () => _visTab, () => { _visTab = true; Rebuild(); }));
        tabs.HorizontalAlignment = HorizontalAlignment.Left;
        tabs.Margin = new Thickness(16, 10, 16, 6);
        DockPanel.SetDock(tabs, Dock.Top); root.Children.Add(tabs);

        // stopka
        var foot = new DockPanel { Margin = new Thickness(16, 10, 16, 14), LastChildFill = false };
        var defaults = new Button { Content = "Defaults ▾", MinHeight = 28, Padding = new Thickness(12, 2, 12, 2) };
        var menu = new ContextMenu { PlacementTarget = defaults, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        var reset = new MenuItem { Header = "Reset settings" };
        reset.Click += (_, _) => { IndicatorLook.CopyLook(new IndicatorSettings(), _vm.Indicators, _id); _vm.IndicatorsChanged(); Rebuild(); };
        var save = new MenuItem { Header = "Save as default" };
        save.Click += (_, _) => IndicatorDefaults.Save(_id, _vm.Indicators);
        menu.Items.Add(reset); menu.Items.Add(save);
        defaults.Click += (_, _) => menu.IsOpen = true;
        DockPanel.SetDock(defaults, Dock.Left); foot.Children.Add(defaults);
        var ok = new Button { Style = Res<Style>("PrimaryButton"), Content = "Ok", MinWidth = 64, MinHeight = 28, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        ok.Click += (_, _) => _close?.Invoke(true);
        var cancel = new Button { Content = "Cancel", MinWidth = 72, MinHeight = 28 };
        cancel.Click += (_, _) => Cancel();
        DockPanel.SetDock(ok, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
        foot.Children.Add(ok); foot.Children.Add(cancel);
        DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);

        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body });
        Content = root;
        Rebuild();
    }

    /// <summary>Zakładka „Visibility” (zrzuty ekranu).</summary>
    internal void ShowVisibility() { _visTab = true; Rebuild(); }

    /// <summary>Przywraca ustawienia wskaźnika sprzed otwarcia okna i zamyka je.</summary>
    public void Cancel()
    {
        IndicatorLook.CopyLook(_snapshot, _vm.Indicators, _id);
        _vm.IndicatorsChanged();
        _close?.Invoke(false);
    }

    private void Rebuild()
    {
        var p = new StackPanel { Margin = new Thickness(16, 6, 16, 6) };
        var k = new SettingsKit(p, _vm.IndicatorsChanged) { Building = true };
        if (_visTab) IndicatorViews.BuildVisibility(k, _vm, _id);
        else IndicatorViews.BuildInputs(k, p, _vm, _id);
        k.Building = false;
        _body.Content = p;
        _tabKit.Refresh();
    }
}

/// <summary>Okno ustawień wskaźnika (jedno naraz); ✕ i Esc działają jak Cancel.</summary>
public sealed class IndicatorSettingsWindow : Window
{
    private static IndicatorSettingsWindow? _current;
    private readonly IndicatorSettingsView _view;
    private bool _done;

    public static void Open(ChartViewModel vm, string id, Window? owner)
    {
        if (_current is { IsLoaded: true } w) w.Close();
        _current = new IndicatorSettingsWindow(vm, id) { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
    }

    private IndicatorSettingsWindow(ChartViewModel vm, string id)
    {
        var d = IndicatorRegistry.Find(id);
        Width = 440; Height = 520; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 360; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("PanelBrush");
        Title = d?.Name ?? id;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        var root = new DockPanel();
        var bar = new Grid { Background = Brushes.Transparent, Height = 44 };
        bar.Children.Add(new TextBlock { Text = Title, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 15, Foreground = (Brush)Application.Current.FindResource("TextBrush") });
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        var close = new Button { Style = (Style)Application.Current.FindResource("CaptionCloseButton"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Cancel" };
        close.Content = new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconClose"), Width = 18, Height = 18 };
        close.Click += (_, _) => _view!.Cancel();
        bar.Children.Add(close);
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        _view = new IndicatorSettingsView(vm, id, keep => { _done = true; Close(); });
        root.Children.Add(new Border { BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = _view });
        Content = new Border { BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(1), Child = root };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) _view.Cancel(); };
        // zamknięcie inną drogą (np. Alt+F4, zamknięcie apki) = Cancel
        Closing += (_, _) => { if (!_done) { _done = true; _view.Cancel(); } };
    }
}

/// <summary>„Save as default”: ustawienia wskaźnika zapamiętane w folderze danych (indicator-defaults.json); nowo dodany wskaźnik dostaje je od razu.</summary>
internal static class IndicatorDefaults
{
    private static Dictionary<string, IndicatorSettings>? _all;
    private static string? FilePath => string.IsNullOrEmpty(DataHub.DataDir) ? null : Path.Combine(DataHub.DataDir, "indicator-defaults.json");

    private static Dictionary<string, IndicatorSettings> All => _all ??= Load();

    public static void Save(string id, IndicatorSettings s)
    {
        var c = s.Clone();
        All[id] = c;
        try { if (FilePath is { } p) File.WriteAllText(p, JsonSerializer.Serialize(All, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Nowo dodany wskaźnik: zapisane ustawienia domyślne (jeśli są) zamiast fabrycznych.</summary>
    public static void ApplyTo(IndicatorSettings s, string id)
    {
        if (All.TryGetValue(id, out var d)) IndicatorLook.CopyLook(d, s, id);
    }

    private static Dictionary<string, IndicatorSettings> Load()
    {
        try
        {
            if (FilePath is not { } p || !File.Exists(p)) return [];
            var d = JsonSerializer.Deserialize<Dictionary<string, IndicatorSettings>>(File.ReadAllText(p)) ?? [];
            foreach (var v in d.Values) v?.Normalize();
            return d.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }
}
