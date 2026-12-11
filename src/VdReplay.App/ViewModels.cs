using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using VdReplay.Core.Symbols;

namespace VdReplay.App;

public abstract class ObservableBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
}

public sealed class ShellViewModel : ObservableBase
{
    private readonly IReadOnlyList<SymbolItem> _all = SymbolCatalog.Default;
    private bool _sessionScreen, _historyOpen;
    private double _historyHeight = 180;
    private string _search = "";
    private SymbolItem? _selected;
    private string _clock = DateTime.Now.ToString("HH:mm:ss");
    private bool _maximized;
    private DispatcherTimer? _timer;

    private bool _syncing;

    public ShellViewModel(ChartWorkspace? charts = null, ReplayViewModel? replay = null)
    {
        Charts = charts ?? new ChartWorkspace();
        Replay = replay ?? new ReplayViewModel(Charts);
        Replay.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ReplayViewModel.SessionTitle)) Raise(nameof(SessionTitle)); };
        Symbols = new ObservableCollection<SymbolItem>(_all);
        _selected = SymbolOf(Charts.Active);
        // lista po lewej pokazuje symbol aktywnego wykresu (klik w inny wykres przestawia zaznaczenie bez przeładowania)
        Charts.ActiveChanged += SyncSelection;
        Charts.Changed += SyncSelection;
        Charts.SymbolRequested += name => _ = ChangeSymbolAsync(name);
        Charts.Confirm = Replay.AskConfirm;
        Charts.ReplayTo = Replay.ReplayToAsync;   // menu PPM wykresu (e7h)
        Workspaces = new WorkspaceList(Charts, Replay, Replay.Settings);
        ToggleSessionScreenCommand = new RelayCommand(() => IsSessionScreen = !IsSessionScreen);
        BackToPanelsCommand = new RelayCommand(() => IsSessionScreen = false);
        OpenSessionCommand = new ParamCommand(o => { if (o is SessionItem it) _ = OpenFromScreenAsync(it); });
        ToggleHistoryCommand = new RelayCommand(() => IsHistoryOpen = !IsHistoryOpen);
        Replay.SessionCreated += () => IsSessionScreen = false;   // nowa sesja = od razu wykres, nie dashboard
        Replay.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ReplayViewModel.HasSession)) Raise(nameof(BackLabel)); };
        if (Replay.Settings is { } s) { _historyOpen = s.TradeHistoryOpen; _historyHeight = Math.Clamp(s.TradeHistoryHeight, 80, 600); }
    }

    /// <summary>Zapisane workspace'y (lista na górnej listwie).</summary>
    public WorkspaceList Workspaces { get; }

    // ───────────────────────── tymczasowy ekran sesji (logo) ─────────────────────────
    /// <summary>Obszar roboczy pokazuje ekran sesji (lista, nowa sesja, konto) zamiast paneli.</summary>
    public bool IsSessionScreen
    {
        get => _sessionScreen;
        set
        {
            if (!Set(ref _sessionScreen, value)) return;
            Raise(nameof(IsPanels));
            Replay.OnDashboard = value;
            if (value && Replay.HasSession)
            {
                // przejście na dashboard: sesja zostaje otwarta (Continue wraca bez wczytywania), stan zapisany bez pytania
                Replay.Pause(save: false);
                Replay.EndHold();
                Replay.BreakActivity();
                Replay.SaveCursor();
            }
            DashboardShown?.Invoke(value);
        }
    }

    /// <summary>Dashboard pokazany (true) / schowany (false) — widok odświeża dane przy pokazaniu.</summary>
    public event Action<bool>? DashboardShown;

    /// <summary>Otwiera sesję o danym id (z dashboardu) i pokazuje panele; już otwarta = tylko powrót.</summary>
    public async Task OpenSessionByIdAsync(string id)
    {
        var it = Replay.Sessions.FirstOrDefault(s => s.Info.Id == id);
        if (it is null)
        {
            Replay.ReloadSessions();
            it = Replay.Sessions.FirstOrDefault(s => s.Info.Id == id);
            if (it is null) return;
        }
        await OpenFromScreenAsync(it);
    }

    /// <summary>„Continue”: wraca do otwartej sesji albo otwiera ostatnio otwieraną.</summary>
    public async Task ContinueAsync()
    {
        if (Replay.HasSession) { IsSessionScreen = false; return; }
        var last = Replay.Sessions.OrderByDescending(s => s.Info.ModifiedUtc).FirstOrDefault();
        if (last is not null) await OpenFromScreenAsync(last);
        else IsSessionScreen = false;
    }

    /// <summary>Podpis przycisku Continue: „NQ — IB breakout #12” (otwarta albo ostatnio otwierana sesja); null = brak sesji.</summary>
    public string? ContinueLabel
    {
        get
        {
            var s = Replay.Active ?? Replay.Sessions.OrderByDescending(x => x.Info.ModifiedUtc).FirstOrDefault()?.Info;
            return s is null ? null : $"{s.SymbolsLabel} — {s.Name}";
        }
    }
    public bool IsPanels => !_sessionScreen;
    public string BackLabel => Replay.HasSession ? "Back to session" : "Back to charts";
    public ICommand ToggleSessionScreenCommand { get; }
    public ICommand BackToPanelsCommand { get; }
    public ICommand OpenSessionCommand { get; }

    /// <summary>Wybór sesji na ekranie sesji: otwiera ją (albo, gdy już otwarta, tylko wraca) i pokazuje panele.</summary>
    private async Task OpenFromScreenAsync(SessionItem it)
    {
        IsSessionScreen = false;
        if (Replay.Active?.Id == it.Info.Id) return;
        await Replay.OpenAsync(it.Info);
    }

    // ───────────────────────── pasek historii trade'ów ─────────────────────────
    public bool IsHistoryOpen
    {
        get => _historyOpen;
        set { if (Set(ref _historyOpen, value)) { if (Replay.Settings is { } s) s.TradeHistoryOpen = value; UiDirty?.Invoke(); } }
    }

    public double HistoryHeight
    {
        get => _historyHeight;
        set { value = Math.Clamp(value, 80, 600); if (Set(ref _historyHeight, value)) { if (Replay.Settings is { } s) s.TradeHistoryHeight = value; UiDirty?.Invoke(); } }
    }

    public ICommand ToggleHistoryCommand { get; }

    /// <summary>Stan UI do zapisu (pasek historii).</summary>
    public event Action? UiDirty;

    // ───────────────────────── pływający pasek rysowania (e7h) ─────────────────────────
    private bool _dbFloat, _dbHorizontal;
    private (double X, double Y)? _dbPos;

    /// <summary>Pasek rysowania odpięty (pływa nad wykresami) — settings.json.</summary>
    public bool DrawBarFloating
    {
        get => Replay.Settings?.DrawBarFloating ?? _dbFloat;
        set { if (DrawBarFloating == value) return; if (Replay.Settings is { } s) s.DrawBarFloating = value; else _dbFloat = value; UiDirty?.Invoke(); DrawBarModeChanged?.Invoke(); }
    }

    /// <summary>Pływający pasek ułożony poziomo (false = pionowo).</summary>
    public bool DrawBarHorizontal
    {
        get => Replay.Settings?.DrawBarHorizontal ?? _dbHorizontal;
        set { if (DrawBarHorizontal == value) return; if (Replay.Settings is { } s) s.DrawBarHorizontal = value; else _dbHorizontal = value; UiDirty?.Invoke(); DrawBarModeChanged?.Invoke(); }
    }

    /// <summary>Położenie pływającego paska: ułamki wolnego miejsca nad wykresami (0..1); null = lewy górny róg.</summary>
    public (double X, double Y)? DrawBarPosition
    {
        get => Replay.Settings is { } s ? s.DrawBarX is { } x && s.DrawBarY is { } y ? (x, y) : null : _dbPos;
        set { if (Replay.Settings is { } s) { s.DrawBarX = value?.X; s.DrawBarY = value?.Y; } else _dbPos = value; UiDirty?.Invoke(); }
    }

    /// <summary>Odpięcie / przypięcie / zmiana orientacji paska rysowania.</summary>
    public event Action? DrawBarModeChanged;

    private SymbolItem SymbolOf(ChartViewModel c) => _all.FirstOrDefault(s => s.Name == c.Instrument.UiName) ?? _all[0];

    private void SyncSelection()
    {
        Raise(nameof(Chart));
        var s = SymbolOf(Charts.Active);
        if (s == _selected) return;
        _syncing = true;
        try { _selected = s; Raise(nameof(SelectedSymbol)); }
        finally { _syncing = false; }
    }

    public ChartWorkspace Charts { get; }
    /// <summary>Aktywny wykres.</summary>
    public ChartViewModel Chart => Charts.Active;
    public ReplayViewModel Replay { get; }
    /// <summary>Serwer MCP (status na listwie); null w zrzutach bez serwera.</summary>
    public McpService? Mcp { get; set; }
    public ObservableCollection<SymbolItem> Symbols { get; }
    public string SessionTitle => Replay.SessionTitle;

    public bool IsMaximized { get => _maximized; set => Set(ref _maximized, value); }
    public string ClockText { get => _clock; private set => Set(ref _clock, value); }

    public string SearchText
    {
        get => _search;
        set
        {
            if (!Set(ref _search, value)) return;
            var keep = _selected;
            Symbols.Clear();
            foreach (var s in SymbolFilter.Apply(_all, value)) Symbols.Add(s);
            _selected = keep;
            Raise(nameof(SelectedSymbol)); // przywraca zaznaczenie w liście, jeśli wiersz nadal jest widoczny
        }
    }

    public SymbolItem? SelectedSymbol
    {
        get => _selected;
        set
        {
            if (value is null) return; // lista zeruje zaznaczenie, gdy filtr ukryje wiersz — pamiętamy ostatni wybór
            if (Set(ref _selected, value) && !_syncing) _ = ChangeSymbolAsync(value.Name);
        }
    }

    /// <summary>Symbol z listy dostaje aktywny wykres; trwająca sesja się nie zamyka (silnik tego wykresu przechodzi na nowy symbol w czasie T).</summary>
    private async Task ChangeSymbolAsync(string name)
    {
        var c = Charts.Active;
        if (Replay.HasSession) await Replay.ChangeChartSymbolAsync(c, name);
        else await c.SetSymbolAsync(name);
        SyncSelection();
    }

    /// <summary>Uruchamia zegar listwy (tylko w prawdziwym oknie).</summary>
    public void StartClock()
    {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => ClockText = DateTime.Now.ToString("HH:mm:ss"), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }
}
