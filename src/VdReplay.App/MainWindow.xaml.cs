using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

public partial class MainWindow : Window
{
    private readonly SettingsStore _store;
    internal string DataDir => _store.DataDir;
    private readonly AppSettings _settings;
    private readonly ShellViewModel _vm;
    private PanelWindowManager? _windows;
    private bool _restartForTheme, _closeConfirmed, _autoplay;
    internal PanelWindowManager? Windows => _windows;

    public MainWindow(SettingsStore store, string? archiveOverride = null)
    {
        _store = store;
        _settings = store.Load();
        VdReplay.Core.Charting.MarketTime.SetDisplay(_settings.ChartTimeZone);   // zębatka Chart time zone (null = strefa systemu)
        AiService.Init(_settings.Ai, store.DataDir);
        CustomHub.Init(store.DataDir);
        var archive = ArchivePaths.Resolve(archiveOverride, _settings.ArchiveRoot, store.DataDir);   // archiwum CME tylko, gdy istnieje; inaczej <data>
        DataHub.Init(store.DataDir, archive);   // instrumenty usera z <data>/instruments — przed odczytem układu wykresów
        PrepareWorkspaces(_settings);
        var svc = new ChartDataService(archive, Path.Combine(store.DataDir, "cache"));
        DepthHub.Init(_settings.DepthRoot, store.DataDir, archive);   // księga L2: zębatka heatmapy, <data>/depth, <archiwum>/ksiega (bez kopiowania)
        DepthHub.RootChanged += r => { _settings.DepthRoot = r; SaveSettings(); };
        var charts = new ChartWorkspace(svc, _settings) { UseGlobalWorkspace = true };
        DataHub.Workspace = charts;
        _vm = new ShellViewModel(charts, new ReplayViewModel(charts, svc, new SessionStore(store.DataDir), _settings));
        _vm.Mcp = new McpService(AiService.Current, charts, _vm.Replay, svc, store.DataDir);
        InitializeComponent();
        MaximizeFix.Attach(this);
        _vm.IsSessionScreen = true;   // e7g: apka startuje z dashboardu
        DataContext = _vm;
        ApplySettings();
        _vm.UiDirty += SaveSettings;                  // pasek historii trade'ów
        _vm.Workspaces.Dirty += SaveSettings;         // lista workspace'ów
        _vm.Charts.Changed += SaveSettings;           // symbol/interwał/sesja/układ/odpięte okna/własne interwały
        _vm.Replay.SettingsDirty += SaveSettings;     // prędkość, RTH skip
        _vm.Charts.Trading.SettingsDirty += SaveSettings;   // Trade panel: ryzyko, kafelki, kontrakt
        AiService.Current.Changed += SaveSettings;          // zębatka AI
        AiService.Current.ShowDialog = _vm.Replay.ShowDialog;
        _windows = new PanelWindowManager(this, _vm.Charts, _vm.Replay);
        Views.PanelAreaView.SnapPx = _settings.SnapPx;               // ustawienia → Windows & workspaces
        Views.SnapLayouts.BarEnabled = _settings.SnapLayoutsBar;
        Loaded += (_, _) =>
        {
            _windows.Sync(); _ = StartChartsAsync();
            if (_settings.StartWithLastSession && !_autoplay && _vm.ContinueLabel is not null) _ = _vm.ContinueAsync();   // ustawienia → General → Start screen
        };   // odpięte okna wracają na swoje miejsca po pokazaniu głównego
        _vm.StartClock();
        _vm.Replay.StartTimer();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        Deactivated += (_, _) => _vm.Replay.EndHold();   // puszczenie klawisza poza oknem nie dotrze
        HookActivity();
        StateChanged += (_, _) => OnStateChanged();
        Closing += (_, e) =>
        {
            // ustawienia → General → Confirm before closing the app (tylko przy otwartej sesji)
            if (!_closeConfirmed && !_restartForTheme && !_autoplay && _settings.ConfirmClose && _vm.Replay.HasSession)
            {
                e.Cancel = true;
                _vm.Replay.AskConfirm("Close VD Replay", $"Close the app? The session \"{_vm.Replay.SessionTitle}\" is saved and opens again with Continue.", "Close", () => { _closeConfirmed = true; Close(); });
                return;
            }
            _vm.Replay.Pause(save: false); _vm.Replay.SaveCursor(); SaveSettings(); _windows?.Shutdown(); _vm.Mcp?.Dispose();
        };
        Application.Current.SessionEnding += (_, _) => _closeConfirmed = true;   // wylogowanie / zamknięcie Windows: bez pytania
        // zębatka → Appearance „Apply”: motyw zapisany globalnie, stan zapisany przez zwykłe zamknięcie, apka startuje od nowa z nowymi kolorami
        Theme.ThemeService.ApplyAndRestart = name =>
        {
            _settings.Theme = string.Equals(name, VdReplay.Core.Theming.ThemeCatalog.DefaultName, StringComparison.OrdinalIgnoreCase) ? null : name;
            _restartForTheme = true;
            Close();
        };
        Closed += (_, _) =>
        {
            if (!_restartForTheme) return;
            try { Theme.ThemeService.StartNewInstance(); } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { CrashLog.Write("Theme restart", ex); }
            Application.Current.Shutdown();
        };
    }

    /// <summary>
    /// Workspace'y: przy pierwszym uruchomieniu po e6a bieżący układ (stary zapis slotów, przeliczony na okna) staje się workspace'em „Main”.
    /// </summary>
    private static void PrepareWorkspaces(AppSettings s)
    {
        var fresh = s.Workspace is null && (s.Workspaces is null || s.Workspaces.Count == 0);   // pierwsze uruchomienie apki
        var cur = s.Workspace ?? ChartLayoutState.Default(s.ChartSymbol, s.ChartInterval, s.ChartSession);
        cur.Normalize(s.ChartSymbol, s.ChartInterval, s.ChartSession);
        s.Workspace = cur;
        s.Workspaces ??= [];
        if (fresh) { s.Workspaces.Add(new WorkspaceEntry { Name = "Default", Layout = cur.Clone() }); s.ActiveWorkspace = "Default"; }   // jeden workspace „Default”, bez drugiego „Main”
        s.ActiveWorkspace = PanelLayout.NormalizeWorkspaces(s.Workspaces, s.ActiveWorkspace, cur);
        // workspace „Default” (wykres + Trade panel z prawej) zawsze na liście — user wybiera i przerabia po swojemu (user 11.12)
        if (!s.Workspaces.Any(w => string.Equals(w.Name, "Default", StringComparison.OrdinalIgnoreCase)))
        {
            var def = ChartLayoutState.Default(s.ChartSymbol, s.ChartInterval, s.ChartSession);
            def.Normalize(s.ChartSymbol, s.ChartInterval, s.ChartSession);
            s.Workspaces.Add(new WorkspaceEntry { Name = "Default", Layout = def });
        }
    }

    /// <summary>
    /// Czas w backteście (e7g): wejście od usera w KAŻDYM oknie apki (główne, odpięte panele, ustawienia) to zdarzenie aktywności;
    /// apka bez fokusu przerywa liczenie.
    /// </summary>
    private void HookActivity()
    {
        var app = Application.Current;
        app.Activated += (_, _) => _vm.Replay.WindowActive = true;
        app.Deactivated += (_, _) => _vm.Replay.WindowDeactivated();
        void Input(object s, RoutedEventArgs e) => _vm.Replay.UserInput();
        EventManager.RegisterClassHandler(typeof(Window), PreviewKeyDownEvent, new KeyEventHandler(Input), true);
        EventManager.RegisterClassHandler(typeof(Window), PreviewMouseDownEvent, new MouseButtonEventHandler(Input), true);
        EventManager.RegisterClassHandler(typeof(Window), PreviewMouseWheelEvent, new MouseWheelEventHandler(Input), true);
        EventManager.RegisterClassHandler(typeof(Window), PreviewMouseMoveEvent, new MouseEventHandler(Input), true);
    }

    /// <summary>Start: wczytuje wszystkie wykresy układu (budowa cache jest szeregowana wewnątrz serwisu danych).</summary>
    private async Task StartChartsAsync()
    {
        await Task.WhenAll(_vm.Charts.Charts.ToList().Select(c => c.StartAsync()));
    }

    /// <summary>Tryb diagnostyczny --autoplay (patrz <see cref="Autoplay"/>).</summary>
    internal void StartAutoplay(string symbol, double speed, double seconds) =>
        _ = Dispatcher.InvokeAsync(async () =>
        {
            _autoplay = true;
            _vm.IsSessionScreen = false;   // diagnostyka odtwarzania: wykresy, nie dashboard
            try { if (speed <= 0) await Autoplay.VerifyAsync(this, _vm, symbol); else await Autoplay.RunAsync(this, _vm, symbol, speed, seconds); }
            catch (Exception ex) { CrashLog.Write("Autoplay", ex); Close(); }
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    // Klawisze replaya działają, gdy fokus jest w oknie, ale nie w polu tekstowym.
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or PasswordBox or System.Windows.Controls.Primitives.TextBoxBase) return;
        if (e.Key == Key.Escape && Views.BindBrush.Current?.BrushLayerView is { } brush) { brush.Cancel(); e.Handled = true; return; }   // pędzel Bind: Esc anuluje
        if (Views.CandleChart.DragKey(e.Key)) { e.Handled = true; return; }   // strzałki w trakcie przeciągania rysunku: świeca / tick (przed krokami replaya)
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat && _vm.Charts.Active is { FootprintEnabled: true } active) { active.ToggleClusterView(); e.Handled = true; return; }   // Footprint view
        if (e.Key == Key.End && Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat && _vm.Charts.Active is { } act) { act.ScrollToLast(); e.Handled = true; return; }   // do ostatniego baru
        if (_vm.Replay.HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, e.IsRepeat)) e.Handled = true;
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_vm.Replay.HandleKeyUp(e.Key == Key.System ? e.SystemKey : e.Key)) e.Handled = true;
    }

    private void ApplySettings()
    {
        var keep = _settings.RememberWindow;   // ustawienia → General → Remember window size and position (wył. = domyślne okno)
        var w = Math.Max(keep ? _settings.WindowWidth : new AppSettings().WindowWidth, MinWidth);
        var h = Math.Max(keep ? _settings.WindowHeight : new AppSettings().WindowHeight, MinHeight);
        var left = keep ? _settings.WindowLeft ?? double.NaN : double.NaN;
        var top = keep ? _settings.WindowTop ?? double.NaN : double.NaN;
        var vs = new Area(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                          SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var wa = SystemParameters.WorkArea;
        var primary = new Area(wa.Left, wa.Top, wa.Width, wa.Height);

        var area = double.IsNaN(left) || double.IsNaN(top)
            ? WindowPlacement.EnsureVisible(new Area(double.MinValue / 4, double.MinValue / 4, w, h), [vs], primary)
            : WindowPlacement.EnsureVisible(new Area(left, top, w, h), [vs], primary);

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = area.Left; Top = area.Top; Width = area.Width; Height = area.Height;
        if (keep && _settings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    // Maksymalizacja = obszar roboczy monitora (MaximizeFix), bez wychodzenia poza ekran, więc bez marginesu.
    private void OnStateChanged()
    {
        var max = WindowState == WindowState.Maximized;
        _vm.IsMaximized = max;
        Root.Margin = new Thickness(0);
    }

    private void SaveSettings()
    {
        try
        {
            var max = WindowState == WindowState.Maximized;
            var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (WindowState != WindowState.Minimized || !b.IsEmpty)
            {
                _settings.WindowLeft = b.Left; _settings.WindowTop = b.Top;
                _settings.WindowWidth = b.Width; _settings.WindowHeight = b.Height;
            }
            _settings.WindowMaximized = max;
            _vm.Charts.ApplyTo(_settings);
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            CrashLog.Write("SaveSettings", ex);
        }
    }
}
