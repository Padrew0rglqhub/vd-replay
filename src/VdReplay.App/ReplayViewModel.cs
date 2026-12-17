using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.App;

public sealed class SessionItem(SessionInfo info) : ObservableBase
{
    public SessionInfo Info { get; } = info;
    public string Name => Info.Name;
    public string Subtitle => Info.Workspace is { Charts.Count: > 1 } w
        ? $"{Info.SymbolsLabel} · {When} · {w.Charts.Count} charts"
        : $"{Info.Symbol} · {When} · {Info.Interval}";
    /// <summary>Kursor sesji; w blind mode tylko dzień tygodnia i godzina.</summary>
    private string When => Info.DatesHidden ? BlindDates.Blind(PlTime.ToLocal(Info.CursorUs), "HH:mm") + " · blind" : PlTime.ToLocal(Info.CursorUs).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    public void Refresh() { Raise(nameof(Name)); Raise(nameof(Subtitle)); }
}

/// <summary>
/// Sesje replaya i sterowanie odtwarzaniem: lista sesji, otwieranie/zamykanie, pasek replaya (play, kroki, prędkość, skoki),
/// zegar odtwarzania (max ~60 klatek/s niezależnie od prędkości), zapis kursora (pauza, zmiana, zamknięcie, co kilka sekund).
/// </summary>
public sealed partial class ReplayViewModel : ObservableBase
{
    public static readonly double[] SpeedChoices = [1, 2, 5, 10, 30, 60, 120, 300];
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(5);

    private readonly ChartWorkspace _ws;
    private readonly ChartDataService? _svc;
    private readonly SessionStore? _store;
    private readonly AppSettings? _settings;
    private ReplayClock? _clock;
    private readonly Dictionary<string, TickDayStore> _stores = [];
    private SessionInfo? _active;
    private SessionItem? _activeItem;
    private DispatcherTimer? _timer;
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private TimeSpan _last, _lastSave;
    private bool _playing, _busy, _loading, _opening, _holding, _holdBack;
    private double _speed = 10;
    private bool _rthSkip = true;
    private string _timeText = "", _notice = "", _loadingText = "Loading ticks…";
    private DialogBase? _dialog;
    /// <summary>Pomiar klatek odtwarzania (tylko tryb --autoplay): czas Play + odświeżenia wykresu w ms na klatkę.</summary>
    internal List<float>? FrameStats { get; set; }

    public ReplayViewModel(ChartWorkspace workspace, ChartDataService? svc = null, SessionStore? store = null, AppSettings? settings = null)
    {
        _ws = workspace; _svc = svc; _store = store; _settings = settings;
        if (settings is not null)
        {
            _speed = SpeedChoices.Contains(settings.ReplaySpeed) ? settings.ReplaySpeed : 10;
            _rthSkip = settings.RthSkip;
        }
        _ws.Changed += OnWorkspaceChanged;
        _ws.TickProvider = ui => _stores.TryGetValue(ui, out var st) ? st : null;
        _ws.EngineBusy = () => IsBusy;
        _ws.ActiveChanged += () => { if (_clock is not null) _clock.Lead = ActiveEngine; };
        _ws.ChartAdded += OnChartAdded;
        _ws.ChartRemoved += OnChartRemoved;
        PlayPauseCommand = new RelayCommand(TogglePlay);
        StepTickCommand = new RelayCommand(() => _ = StepAsync(false));
        ShotCommand = new RelayCommand(() => _ws.Trading.ManualShot());
        StepCandleCommand = new RelayCommand(() => _ = StepAsync(true));
        StepBackCommand = new RelayCommand(() => _ = StepBackAsync());
        JumpCommand = new ParamCommand(o => { if (o is string k) _ = JumpAsync(k); });
        NewSessionCommand = new RelayCommand(ShowNewSession);
        CloseSessionCommand = new RelayCommand(() => _ = CloseSessionAsync());
        ToggleRthSkipCommand = new RelayCommand(() => RthSkip = !RthSkip);
        RenameCommand = new ParamCommand(o => { if (o is SessionItem it) ShowRename(it); });
        DeleteCommand = new ParamCommand(o => { if (o is SessionItem it) ShowDelete(it); });
        LoadSessions();
        VdReplay.Core.Charting.MarketTime.DisplayChanged += () => { _timeText = ""; UpdateTimeText(); foreach (var s in Sessions) s.Refresh(); };
    }

    // ───────────────────────── stan ─────────────────────────
    public ObservableCollection<SessionItem> Sessions { get; } = [];
    public bool HasSessions => Sessions.Count > 0;
    public bool HasSession => _active is not null;
    public string SessionTitle => _active?.Name ?? "No session";
    public SessionInfo? Active => _active;
    /// <summary>Silnik aktywnego wykresu (jego kursor = czas sesji, o ile dane tego symbolu już się zaczęły).</summary>
    public ReplayEngine? Engine => _clock is null ? null : ActiveEngine;
    internal ReplayClock? Clock => _clock;
    internal int TicksLoadedDays => _stores.Values.Sum(s => s.LoadedCount);
    private ReplayEngine? ActiveEngine => _ws.Active.Engine ?? _clock?.Engines.FirstOrDefault();
    internal bool IsBusy => _busy || _opening;
    /// <summary>Czas sesji T (µs epoch UTC) — jeden dla wszystkich wykresów; 0 poza sesją.</summary>
    public long TimeUs => _clock?.TimeUs ?? 0;
    public bool IsPlaying { get => _playing; private set { if (Set(ref _playing, value)) { Raise(nameof(PlayLabel)); if (_clock is not null) foreach (var e in _clock.Engines) e.Playing = value; } } }
    public string PlayLabel => _playing ? "Pause (Space)" : "Play (Space)";
    public bool IsLoading { get => _loading; private set => Set(ref _loading, value); }
    public string LoadingText { get => _loadingText; private set => Set(ref _loadingText, value); }
    public string TimeText { get => _timeText; private set => Set(ref _timeText, value); }
    public string Notice { get => _notice; internal set => Set(ref _notice, value); }
    public double Speed { get => _speed; private set { if (Set(ref _speed, value)) { Raise(nameof(SpeedLabel)); if (_settings is not null) _settings.ReplaySpeed = value; SettingsDirty?.Invoke(); } } }
    /// <summary>Położenie pływającego paska (ułamki 0..1 wolnego miejsca); null = domyślne.</summary>
    public (double X, double Y)? BarPosition =>
        _settings is { ReplayBarX: { } x, ReplayBarY: { } y } ? (x, y) : null;

    /// <summary>Tryb paska: false = zadokowany pod osią czasu (domyślnie), true = pływający.</summary>
    public bool BarFloating
    {
        get => _settings?.ReplayBarFloating ?? false;
        set
        {
            if (_settings is null || _settings.ReplayBarFloating == value) return;
            _settings.ReplayBarFloating = value;
            Raise(nameof(BarFloating)); Raise(nameof(BarDocked));
            SettingsDirty?.Invoke();
        }
    }
    public bool BarDocked => !BarFloating;
    private RelayCommand? _toggleBar;
    public RelayCommand ToggleBarFloatingCommand => _toggleBar ??= new(() => BarFloating = !BarFloating);

    public void SetBarPosition((double X, double Y)? pos)
    {
        if (_settings is null) return;
        _settings.ReplayBarX = pos?.X; _settings.ReplayBarY = pos?.Y;
        SettingsDirty?.Invoke();
    }

    public string SpeedLabel => SpeedText(_speed);
    public bool RthSkip
    {
        get => _rthSkip;
        set { if (Set(ref _rthSkip, value)) { if (_clock is not null) _clock.RthSkip = value; if (_settings is not null) _settings.RthSkip = value; Raise(nameof(RthSkipText)); SettingsDirty?.Invoke(); } }
    }
    public string RthSkipText => _rthSkip ? "On" : "Off";
    public DialogBase? Dialog { get => _dialog; private set => Set(ref _dialog, value); }

    public SessionItem? SelectedSession
    {
        get => _activeItem;
        set { if (value is not null && value != _activeItem) _ = OpenAsync(value.Info); else Raise(); }
    }

    public ICommand PlayPauseCommand { get; }
    public ICommand StepTickCommand { get; }
    /// <summary>aparat na pasku replaya: zrzut okien apki teraz.</summary>
    public ICommand ShotCommand { get; }
    public ICommand StepCandleCommand { get; }
    /// <summary>Krok świecy wstecz (←): ostatnia widoczna świeca aktywnego wykresu znika, wszystkie wykresy cofają się do tego samego T.</summary>
    public ICommand StepBackCommand { get; }
    public ICommand JumpCommand { get; }
    public ICommand NewSessionCommand { get; }
    public ICommand CloseSessionCommand { get; }
    public ICommand ToggleRthSkipCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand DeleteCommand { get; }

    /// <summary>Okno powinno zapisać ustawienia (prędkość, RTH skip).</summary>
    public event Action? SettingsDirty;
    /// <summary>Sesja utworzona w oknie Nowa sesja i otwarta — powłoka chowa dashboard (od razu wykres).</summary>
    public event Action? SessionCreated;

    public static string SpeedText(double s) => s.ToString("0", CultureInfo.InvariantCulture) + "×";

    // ───────────────────────── sesje: lista ─────────────────────────
    /// <summary>Lista sesji od nowa z dysku (po zmianach z dashboardu: duplikat, kosz).</summary>
    internal void ReloadSessions()
    {
        var keep = _active?.Id;
        LoadSessions();
        if (keep is not null)
        {
            var i = Sessions.ToList().FindIndex(s => s.Info.Id == keep);
            if (i >= 0 && _active is not null) { Sessions[i] = new SessionItem(_active); _activeItem = Sessions[i]; }
        }
    }

    private void LoadSessions()
    {
        Sessions.Clear();
        if (_store is null) return;
        foreach (var s in _store.List()) Sessions.Add(new SessionItem(s));
        Raise(nameof(HasSessions));
    }

    /// <summary>Okno Nowa sesja (e7g) — jedyna droga tworzenia sesji: dashboard (New session), lista sesji, pasek, skrót.</summary>
    internal void ShowNewSession()
    {
        if (_svc is null || _store is null || _opening) return;
        var svc = _svc;
        ShowDialog(new NewSessionDialog(NewSessionContext(ui => svc.TradingDays(Instrument.ByUiName(ui)))));
    }

    /// <summary>Dni z danymi instrumentu (pusto = brak instrumentu albo danych) — przewodnik szuka dnia demo BTC.</summary>
    internal SortedSet<DateOnly> DaysOf(string symbol) =>
        _svc is not null && Instrument.Find(symbol) is { } inst ? _svc.TradingDays(inst) : [];

    /// <summary>Otoczenie okna Nowa sesja (zrzuty podają własne dni).</summary>
    internal NewSessionContext NewSessionContext(Func<string, SortedSet<DateOnly>> days) => new()
    {
        Symbol = _ws.Active.Instrument.UiName,
        Days = days,
        Create = CreateAndOpenAsync,
        DataDir = string.IsNullOrEmpty(DataHub.DataDir) ? null : DataHub.DataDir,
        Workspaces = _settings?.Workspaces?.Select(w => w.Name).ToList() ?? [],
        ActiveWorkspace = _settings?.Workspaces is not null ? _settings.ActiveWorkspace : null,
        MaxContracts = _ws.Trading.Settings.MaxContracts,
        RthSkip = _rthSkip,
        DefaultCommission = _settings?.DefaultCommission ?? 0,
        DefaultSlippageTicks = _settings?.DefaultSlippageTicks ?? 0,
        BlindSessions = Sessions.Count(s => s.Info.Blind),
        GetData = sym => Views.GetDataWindow.Open(System.Windows.Application.Current?.MainWindow, sym),
    };

    /// <summary>Tworzy sesję (plik session.json) i od razu ją otwiera.</summary>
    public Task CreateAndOpenAsync(string name, string symbol, long startUs, double? startBalance = null) =>
        CreateAndOpenAsync(new NewSessionRequest(name, symbol, startUs, null, startBalance ?? SimAccount.DefaultStartBalance, [], null, false, 0, 0, null,
            _ws.Trading.Settings.MaxContracts, _rthSkip));

    /// <summary>Sesja z okna Nowa sesja: układ z wybranego workspace'u (albo bieżący), konto SIM z saldem, prowizją, poślizgiem i (Prop firm) challenge'em.</summary>
    public async Task CreateAndOpenAsync(NewSessionRequest r)
    {
        if (_store is null) return;
        var st = r.Workspace is { } wn && _settings?.Workspaces?.FirstOrDefault(w => w.Name == wn) is { } we && wn != _settings.ActiveWorkspace
            ? we.Layout.Clone() : _ws.ToState();
        st.Drawings = null;
        st.Normalize();
        if (st.Charts[st.Active].Symbol != r.Symbol) st.Charts[st.Active].Symbol = r.Symbol;   // symbol z okna nowej sesji dostaje aktywny wykres
        var info = _store.Create(r.Name, r.StartUs, st);
        info.Activity = new VdReplay.Core.Stats.SessionActivity();   // nowa sesja: pełna historia aktywności od pierwszej chwili
        info.Tags = r.Tags.Count > 0 ? r.Tags : null;
        info.Blind = r.Blind;
        info.EndUs = r.EndUs;
        try { _store.Save(info, allowCursorBack: true); } catch (Exception ex) { CrashLog.Write("Create session", ex); }
        // konto SIM z okna nowej sesji (sim.json obok session.json); Prop firm = challenge od pierwszej chwili
        var acc = new SimAccount { StartBalance = r.Balance, Commission = Math.Max(0, r.Commission), SlippageTicks = Math.Max(0, r.SlippageTicks) };
        var broker = new SimBroker(acc.Spec, r.Balance) { SlippageTicks = acc.SlippageTicks };
        if (r.Prop is { } rules) broker.StartProp(rules);
        try { SimStore.Save(System.IO.Path.Combine(_store.Root, info.Id), acc, broker, info.Id, info.Name); }
        catch (Exception ex) { CrashLog.Write("Create sim account", ex); }
        if (r.MaxContracts != _ws.Trading.Settings.MaxContracts) { _ws.Trading.Settings.MaxContracts = r.MaxContracts; _ws.Trading.TouchSettings(); }
        RthSkip = r.RthSkip;
        Sessions.Insert(0, new SessionItem(info)); Raise(nameof(HasSessions));
        await OpenAsync(info);
        SessionCreated?.Invoke();
    }

    private void ShowRename(SessionItem it) =>
        ShowDialog(new PromptDialog("Rename session", "Name", it.Info.Name, "Rename", name =>
        {
            it.Info.Name = name;
            try { _store?.Save(it.Info); } catch (Exception ex) { CrashLog.Write("Rename session", ex); }
            it.Refresh();
            if (it == _activeItem) Raise(nameof(SessionTitle));
        }));

    private void ShowDelete(SessionItem it) =>
        ShowDialog(new ConfirmDialog("Delete session", $"Delete \"{it.Info.Name}\"? Its saved position will be lost.", "Delete", () => _ = DeleteAsync(it)));

    private async Task DeleteAsync(SessionItem it)
    {
        if (it == _activeItem) await CloseSessionAsync(save: false);
        try { _store?.Delete(it.Info.Id); } catch (Exception ex) { CrashLog.Write("Delete session", ex); }
        Sessions.Remove(it);
        Raise(nameof(HasSessions));
    }

    internal AppSettings? Settings => _settings;

    /// <summary>Okno z polem tekstowym (np. nazwa workspace'u).</summary>
    internal void AskText(string title, string label, string value, string ok, Action<string> done) => ShowDialog(new PromptDialog(title, label, value, ok, done));

    /// <summary>Okno potwierdzenia (np. „Close Bind?”).</summary>
    internal void AskConfirm(string title, string text, string ok, Action yes) => ShowDialog(new ConfirmDialog(title, text, ok, yes));

    internal void ShowDialog(DialogBase d)
    {
        d.CloseAction = () => { if (Dialog == d) Dialog = null; };
        Dialog = d;
    }

    // ───────────────────────── sesje: otwieranie / zamykanie ─────────────────────────
    /// <summary>Przełączenie workspace'u: w trwającej sesji otwiera ją ponownie w tym samym czasie z nowym układem okien.</summary>
    internal async Task ApplyWorkspaceAsync(ChartLayoutState layout)
    {
        if (_active is { } info)
        {
            SaveCursor();
            await OpenAsync(info, PanelLayout.ForSession(layout, info.Workspace));
            return;
        }
        layout.Drawings = _ws.Drawings.Any ? _ws.Drawings.Clone() : null;
        _ws.ApplyState(layout);
        await Task.WhenAll(_ws.Charts.ToList().Select(c => c.StartAsync()));
    }

    /// <param name="layout">Układ do otwarcia (przełączenie workspace'u); null = workspace + dane sesji (<see cref="ChartWorkspace.LayoutForSession"/>).</param>
    public async Task OpenAsync(SessionInfo info, ChartLayoutState? layout = null)
    {
        if (_opening || _svc is null || _store is null) { Raise(nameof(SelectedSession)); return; }
        _opening = true;
        var sw = Stopwatch.StartNew();
        try
        {
            await CloseSessionAsync(reaggregate: false);
            Notice = "";
            _ws.ApplyState(layout ?? _ws.LayoutForSession(info.EnsureWorkspace()));
            var charts = _ws.Charts.ToList();
            IsLoading = true; LoadingText = "Opening session…";

            var m1s = new Dictionary<string, M1Bar[]>();
            foreach (var inst in charts.Select(c => c.Instrument).Distinct())
            {
                var m1 = await charts.First(c => c.Instrument == inst).FetchM1Async(inst);
                if (m1 is null) { Notice = $"No {inst.UiName} data"; return; }
                m1s[inst.UiName] = m1;
            }
            foreach (var c in charts) c.SetStatus("Opening session…");
            var cursor = Math.Max(info.CursorUs, info.StartUs);
            var engines = new List<(ChartViewModel Chart, ReplayEngine Engine, TickDayStore Store)>();
            foreach (var c in charts)
            {
                c.PrepareForReplay(c.Instrument, c.Interval, c.Mode, m1s[c.Instrument.UiName]);
                var e = CreateEngine(c.Instrument, c.Interval, c.Mode, m1s[c.Instrument.UiName], out var store);
                engines.Add((c, e, store));
            }
            var results = await Task.WhenAll(engines.Select(x => Task.Run(() => SeekBlocking(x.Engine, x.Store, cursor))));
            if (results.Any(r => r.Status == AdvanceStatus.Rejected)) { Notice = "Could not open session"; foreach (var c in charts) c.SetStatus(""); return; }
            Activate(info, cursor, engines.Select(x => (x.Chart, x.Engine)).ToList());
            CrashLog.Info($"open session '{info.Name}' {string.Join("+", charts.Select(c => $"{c.Instrument.UiName} {c.Interval.Label}"))}: {sw.ElapsedMilliseconds} ms ({string.Join(", ", engines.Select(x => x.Engine.Count))} candles)");
        }
        catch (Exception ex)
        {
            CrashLog.Write("Open session", ex);
            Notice = "Could not open session: " + ex.Message;
            foreach (var c in _ws.Charts) c.SetStatus("");
        }
        finally
        {
            IsLoading = false;
            foreach (var c in _ws.Charts) if (c.Engine is not null) c.SetStatus("");
            _opening = false;
            Raise(nameof(SelectedSession));
        }
    }

    /// <summary>Synchroniczne otwarcie (tryb zrzutów): bez wątku UI w pętli zdarzeń.</summary>
    internal void OpenForSnapshot(SessionInfo info, int? maxDays)
    {
        _ws.ApplyState(_ws.LayoutForSession(info.EnsureWorkspace()));
        var charts = _ws.Charts.ToList();
        var engines = new List<(ChartViewModel Chart, ReplayEngine Engine)>();
        var cursor = Math.Max(info.CursorUs, info.StartUs);
        foreach (var c in charts)
        {
            c.LoadSync(maxDays, aggregate: false);
            c.PrepareForReplay(c.Instrument, c.Interval, c.Mode, c.M1);
            var e = CreateEngine(c.Instrument, c.Interval, c.Mode, c.M1, out var store);
            Task.Run(() => SeekBlocking(e, store, cursor)).GetAwaiter().GetResult();
            engines.Add((c, e));
        }
        var item = Sessions.FirstOrDefault(s => s.Info.Id == info.Id);
        if (item is null) { item = new SessionItem(info); Sessions.Insert(0, item); Raise(nameof(HasSessions)); }
        Activate(info, cursor, engines);
    }

    /// <summary>Zrzuty/pomiary: jeden krok świecy wstecz synchronicznie (z wczytaniem brakujących dni ticków).</summary>
    internal void StepBackForSnapshot()
    {
        if (_clock is null || ActiveEngine is not { } active) return;
        for (var i = 0; i < 1000; i++)
        {
            var r = _clock.StepBack(active, BackFloorUs);
            if (r.Status != AdvanceStatus.Waiting) break;
            r.LoadPending();
        }
        AfterAdvance();
    }

    /// <summary>Zrzuty: kursor do <paramref name="targetUs"/> (do przodu albo cofnięcie) synchronicznie, z wczytaniem dni ticków.</summary>
    internal void MoveForSnapshot(long targetUs)
    {
        if (_clock is null) return;
        for (var i = 0; i < 1000; i++)
        {
            var r = targetUs >= _clock.TimeUs ? _clock.Seek(targetUs) : _clock.Rewind(targetUs);
            if (r.Status != AdvanceStatus.Waiting) break;
            r.LoadPending();
        }
        AfterAdvance();
    }

    private TickDayStore StoreFor(Instrument inst)
    {
        if (!_stores.TryGetValue(inst.UiName, out var store))
        {
            _stores[inst.UiName] = store = _svc!.TickStore(inst);   // to samo źródło ticków co podgląd świec V/T poza sesją
            store.OnError = (day, ex) => CrashLog.Write("Prefetch ticks " + day, ex);
            // footprint korzysta z ticków już wczytanych przez replay (bez drugiego czytania pliku)
            var s = store;
            _svc.Footprints(inst).TickSource = day => s.TryGet(day, out var t) ? t : null;
        }
        return store;
    }

    private ReplayEngine CreateEngine(Instrument inst, ChartInterval iv, SessionMode mode, M1Bar[] m1, out TickDayStore store)
    {
        store = StoreFor(inst);
        return new ReplayEngine(inst, m1, store, _svc!.FirstTickMinute(inst), iv, mode, _svc.VtCache) { RthSkip = _rthSkip };
    }

    private static AdvanceResult SeekBlocking(ReplayEngine e, ITickDayProvider store, long cursorUs)
    {
        for (var i = 0; i < 1000; i++)
        {
            var r = e.Seek(cursorUs);
            if (r.Status != AdvanceStatus.Waiting) return r;
            store.Load(r.Day!);
        }
        return AdvanceResult.Rejected;
    }

    private void Activate(SessionInfo info, long cursor, List<(ChartViewModel Chart, ReplayEngine Engine)> engines)
    {
        var clock = new ReplayClock(cursor) { RthSkip = _rthSkip };
        foreach (var (_, e) in engines) clock.Add(e);
        _clock = clock; _active = info;
        BlindDates.Set(info.DatesHidden);
        BeginTracking(info, cursor);
        _activeItem = Sessions.FirstOrDefault(s => s.Info.Id == info.Id);
        foreach (var (c, e) in engines) c.AttachEngine(e);
        clock.Lead = ActiveEngine;
        _simSources.Clear();
        _ws.Trading.Open(_store is null ? null : System.IO.Path.Combine(_store.Root, info.Id), info, cursor, SimSourceFor, Underlyings());
        _lastSave = _sw.Elapsed;
        UpdateTimeText();
        Raise(nameof(HasSession)); Raise(nameof(SessionTitle)); Raise(nameof(SelectedSession));
        SaveCursor();
    }

    public async Task CloseSessionAsync(bool save = true, bool reaggregate = true)
    {
        if (_active is null) return;
        Pause(save: false);
        EndTracking();
        if (save) SaveCursor();
        _ws.Trading.Close();
        _clock = null; _active = null; _activeItem = null;
        BlindDates.Set(false);
        foreach (var s in _stores.Values) s.Clear();
        foreach (var inst in Instrument.All) if (_stores.ContainsKey(inst.UiName)) _svc?.Footprints(inst).Clear();
        foreach (var inst in Instrument.All) if (_stores.ContainsKey(inst.UiName)) _svc!.Footprints(inst).TickSource = null;
        _stores.Clear();
        TimeText = ""; _ws.TimeText = ""; _ws.TimeUs = 0; Notice = ""; IsLoading = false;
        Raise(nameof(HasSession)); Raise(nameof(SessionTitle)); Raise(nameof(SelectedSession));
        await Task.WhenAll(_ws.Charts.ToList().Select(c => c.DetachEngineAsync(reaggregate)));
    }

    private void OnWorkspaceChanged()
    {
        if (_active is null || _opening) return;
        SaveCursor();
    }

    // ───────────────────────── wykresy w trakcie sesji ─────────────────────────
    private void OnChartAdded(ChartViewModel c)
    {
        if (_clock is null || _opening || c.Engine is not null) return;
        _ = AddEngineAsync(c);
    }

    private void OnChartRemoved(ChartViewModel c)
    {
        if (_clock is null || c.Engine is not { } e) return;
        _clock.Remove(e);
        c.ReleaseEngine();
    }

    /// <summary>Nowy wykres w trwającej sesji: silnik ustawiony na bieżący czas T, od razu na wspólnym zegarze.</summary>
    private async Task AddEngineAsync(ChartViewModel c)
    {
        try
        {
            var clock = _clock;
            if (clock is null || _svc is null) return;
            var inst = c.Instrument;
            var m1 = await c.FetchM1Async(inst);
            if (m1 is null) return;
            c.SetStatus("Opening chart…");
            c.PrepareForReplay(inst, c.Interval, c.Mode, m1);
            var e = CreateEngine(inst, c.Interval, c.Mode, m1, out var store);
            var t = clock.TimeUs;
            await Task.Run(() => SeekBlocking(e, store, t));
            if (_clock != clock || !_ws.Charts.Contains(c)) return;
            clock.Add(e);                       // T mógł pójść do przodu w trakcie — Sync dogoni
            c.AttachEngine(e);
            c.SetStatus("");
            if (clock.Lead is null) clock.Lead = ActiveEngine;
            SaveCursor();
        }
        catch (Exception ex) { CrashLog.Write("Add chart to session", ex); c.SetStatus("Could not open chart: " + ex.Message); }
    }

    /// <summary>Klik symbolu w panelu: w trakcie sesji podmienia symbol wykresu (nowy silnik na czasie T), sesja trwa.</summary>
    public async Task ChangeChartSymbolAsync(ChartViewModel c, string uiName)
    {
        var inst = Instrument.ByUiName(uiName);
        if (inst == c.Instrument) return;
        if (_clock is null || _svc is null) { await c.SetSymbolAsync(uiName); return; }
        if (_busy || _opening) return;
        _busy = true;
        Pause(save: false);
        var clock = _clock;
        try
        {
            var m1 = await c.FetchM1Async(inst);
            if (m1 is null) return;
            c.SetStatus("Opening chart…");
            var e = CreateEngine(inst, c.Interval, c.Mode, m1, out var store);
            var t = clock.TimeUs;
            var r = await Task.Run(() => SeekBlocking(e, store, t));
            if (r.Status == AdvanceStatus.Rejected || _clock != clock) return;
            if (c.Engine is { } old) clock.Remove(old);
            clock.Add(e);
            c.SwapEngine(inst, m1, e);
            clock.Lead = ActiveEngine;
            c.SetStatus("");
            UpdateTimeText();
        }
        catch (Exception ex) { CrashLog.Write("Change chart symbol", ex); Notice = "Could not change symbol: " + ex.Message; c.SetStatus(""); }
        finally { _busy = false; _last = _sw.Elapsed; }
    }

    /// <summary>Zapisuje czas sesji T i układ wykresów (pauza, zmiana, zamknięcie aplikacji, co kilka sekund odtwarzania).</summary>
    public void SaveCursor()
    {
        if (_active is null || _clock is null || _store is null) return;
        try
        {
            _active.CursorUs = _clock.TimeUs;
            _active.Workspace = _ws.ToState();
            _store.Save(_active, allowCursorBack: true);   // po cofnięciu zapisany kursor też idzie w tył
            _ws.Trading.Save();
            _activeItem?.Refresh();
            _lastSave = _sw.Elapsed;
        }
        catch (Exception ex) { CrashLog.Write("Save session", ex); }
    }

    // ───────────────────────── odtwarzanie ─────────────────────────
    /// <summary>Uruchamia zegar odtwarzania (tylko w prawdziwym oknie).</summary>
    public void StartTimer()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => OnFrame(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    public void TogglePlay()
    {
        if (_clock is null || _busy || _ws.AnyRebuilding) return;
        if (_playing) { Pause(); return; }
        if (_clock.AllAtEnd) { Notice = "End of archive"; return; }
        Notice = "";
        _last = _sw.Elapsed;
        IsPlaying = true;
    }

    public void Pause(bool save = true)
    {
        if (!_playing) return;
        IsPlaying = false;
        if (save) SaveCursor();
    }

    public void SetSpeed(double s) => Speed = s;

    private void OnFrame()
    {
        var now = _sw.Elapsed;
        if (_clock is null || !(_playing || _holding) || _busy || _ws.AnyRebuilding) { _last = now; return; }
        var dt = now - _last; _last = now;
        if (dt > TimeSpan.FromMilliseconds(100)) dt = TimeSpan.FromMilliseconds(100);
        var delta = (long)(dt.TotalSeconds * _speed * 1_000_000d);
        if (delta < 1) return;
        try
        {
            if (_holding && _holdBack)
            {
                var rb = _clock.RewindBy(delta, BackFloorUs);
                AfterAdvance();
                if (rb.Status == AdvanceStatus.Waiting) _ = WaitForDayAsync(rb);
                else if (rb.Status == AdvanceStatus.Rejected) { EndHold(); Notice = "Start of the session - cannot go back further"; }
                else if (now - _lastSave > SaveEvery) SaveCursor();
                return;
            }
            var t0 = FrameStats is null ? 0 : Stopwatch.GetTimestamp();
            var r = _clock.Play(delta);
            AfterAdvance();
            if (FrameStats is not null) FrameStats.Add((float)Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            if (r.Status == AdvanceStatus.Waiting) _ = WaitForDayAsync(r);
            else if (r.Status == AdvanceStatus.End) { Pause(); _holding = false; Notice = "End of archive"; }
            else if (now - _lastSave > SaveEvery) SaveCursor();
        }
        catch (Exception ex) { CrashLog.Write("Replay frame", ex); Pause(); Notice = "Replay error: " + ex.Message; }
    }

    private async Task WaitForDayAsync(ClockResult r)
    {
        _busy = true; LoadingText = "Loading ticks…"; IsLoading = true;
        try { await Task.Run(r.LoadPending); }
        catch (Exception ex) { CrashLog.Write("Load ticks " + r.Day, ex); Pause(); Notice = $"Could not read ticks for {r.Day}"; }
        finally { IsLoading = false; _busy = false; _last = _sw.Elapsed; }
    }

    private void AfterAdvance()
    {
        if (_clock is not null) { _ws.Trading.Sync(_clock.TimeUs, Underlyings()); TrackCursor(_clock.TimeUs); CheckEnd(_clock.TimeUs); }
        _ws.NotifyFrame();
        UpdateTimeText();
    }

    private readonly Dictionary<string, (M1Bar[] M1, ITickDayProvider? Ticks, SimSource Src)> _simSources = [];

    /// <summary>Symbole wykresów (ceny dla Trade panelu i DOM-u).</summary>
    private List<string> Underlyings() => _ws.Charts.Select(c => c.Instrument.UiName).Distinct().ToList();

    /// <summary>Ceny symulatora: ticki replaya (te same dni w pamięci co wykres) i M1 wykresu tego symbolu; brak wykresu = brak cen.</summary>
    private SimSource? SimSourceFor(string ui)
    {
        if (_svc is null) return null;
        var c = _ws.Charts.FirstOrDefault(x => x.Instrument.UiName == ui && x.M1 is { Length: > 0 });
        if (c is null) return null;
        _stores.TryGetValue(ui, out var st);
        if (_simSources.TryGetValue(ui, out var have) && ReferenceEquals(have.M1, c.M1) && ReferenceEquals(have.Ticks, st)) return have.Src;
        var src = new SimSource(st, c.M1, _svc.FirstTickMinute(c.Instrument) * 1_000_000L);
        _simSources[ui] = (c.M1, st, src);
        return src;
    }

    private void UpdateTimeText()
    {
        if (_clock is null) return;
        _ws.TimeUs = _clock.TimeUs;
        var t = BlindDates.On ? BlindDates.Blind(PlTime.ToLocal(_clock.TimeUs), "HH:mm:ss") : PlTime.Format(_clock.TimeUs);
        if (t != _timeText) { TimeText = t; _ws.TimeText = t; }
    }

    /// <summary>„End: Custom” z okna Nowa sesja: po dojściu do końca replay staje, a blind mode odsłania daty (sesja zakończona).</summary>
    private void CheckEnd(long us)
    {
        if (_active is not { EndUs: { } end } info || us < end) return;
        if (IsPlaying) Pause();
        if (info.Blind && !info.BlindRevealed) { RevealDates(info); Notice = "Session end reached - dates revealed"; }
        else if (Notice.Length == 0) Notice = "Session end reached";
    }

    /// <summary>Koniec blind mode: daty znów widać (zapis w session.json, etykiety od nowa).</summary>
    internal void RevealDates(SessionInfo info)
    {
        if (_active is { } a && a.Id == info.Id) info = a;
        info.BlindRevealed = true;
        try { _store?.Save(info, allowCursorBack: info == _active); } catch (Exception ex) { CrashLog.Write("Reveal dates", ex); }
        if (info == _active) { BlindDates.Set(false); _timeText = ""; UpdateTimeText(); _ws.NotifyFrame(); }
        Sessions.FirstOrDefault(s => s.Info.Id == info.Id)?.Refresh();
    }

    // ───────────────────────── kroki i skoki ─────────────────────────
    private async Task StepAsync(bool candle)
    {
        if (_clock is null || _busy || _ws.AnyRebuilding) return;
        Pause(save: false);
        var clock = _clock;
        var active = ActiveEngine;
        clock.Lead = active;
        await RunAsync(() => candle && active is not null ? clock.StepCandle(active) : clock.StepTick(), heavy: false);
    }

    /// <summary>Najdalej, dokąd da się cofnąć: początek sesji (T zapisany w sesji nie może być wcześniejszy, bo otwarcie sesji go przycina).</summary>
    private long BackFloorUs => _active?.StartUs ?? long.MinValue;

    private async Task StepBackAsync()
    {
        if (_clock is null || _busy || _ws.AnyRebuilding) return;
        Pause(save: false);
        var clock = _clock;
        var active = ActiveEngine;
        if (active is null) return;
        var floor = BackFloorUs;
        await RunAsync(() => clock.StepBack(active, floor), heavy: false, rejected: "Start of the session - cannot go back further");
    }

    /// <summary>Własne cele menu Jump (globalne, settings.json); brak zapisanej listy = gotowe przykłady.</summary>
    internal IReadOnlyList<JumpTarget> JumpTargets => _settings?.JumpTargets ?? JumpTarget.Defaults();
    /// <summary>Lista do edycji w oknie „Jump targets”: pierwsza edycja zapisuje przykłady jako własną listę.</summary>
    internal List<JumpTarget> EditableJumpTargets() => _settings is null ? JumpTarget.Defaults() : _settings.JumpTargets ??= JumpTarget.Defaults();
    internal void JumpTargetsChanged() => SettingsDirty?.Invoke();

    private async Task JumpAsync(string kind)
    {
        if (_clock is null || _busy || _ws.AnyRebuilding) return;
        var t = _clock.TimeUs;
        var lead = ActiveEngine;
        long target;
        switch (kind)
        {
            case "15m": target = t + 15 * 60_000_000L; break;
            case "1h": target = t + 60 * 60_000_000L; break;
            case "rth": target = lead?.NextRthOpenUs(t) ?? t; break;
            case "day": target = ReplayEngine.NextTradingDayStartUs(t); break;
            case var k when k.StartsWith("jt:", StringComparison.Ordinal):
                {
                    var list = JumpTargets;
                    if (!int.TryParse(k.AsSpan(3), out var idx) || idx < 0 || idx >= list.Count) return;
                    target = list[idx].NextUs(t);
                    if (target == long.MinValue) return;
                    if (target > _clock.Engines.Max(e => e.EndLimitUs)) { Notice = "That moment is after the end of the archive"; return; }
                    break;
                }
            case "date":
                ShowDialog(new JumpDateDialog(t, _clock.Engines.Max(e => e.EndLimitUs), us => JumpToAsync(us)));
                return;
            default: return;
        }
        await JumpToAsync(target);
    }

    /// <summary>
    /// Menu PPM wykresu „Replay to this date”: kursor na <paramref name="targetUs"/>. Wstecz = cofanie (jak ←: dziennik stanów SIM i propa się cofa,
    /// nie dalej niż początek sesji), do przodu = skok jak Jump.
    /// </summary>
    public async Task ReplayToAsync(long targetUs)
    {
        if (_clock is null || _busy || _ws.AnyRebuilding) return;
        Pause(save: false);
        var clock = _clock;
        if (targetUs >= clock.TimeUs) { await RunAsync(() => clock.Seek(targetUs), heavy: true); return; }
        var target = Math.Max(targetUs, BackFloorUs);
        await RunAsync(() => clock.Rewind(target), heavy: true, rejected: "Start of the session - cannot go back further");
    }

    public async Task JumpToAsync(long targetUs)
    {
        if (_clock is null || _busy || _ws.AnyRebuilding) return;
        Pause(save: false);
        var clock = _clock;
        if (targetUs < clock.TimeUs) { Notice = "Jumping back is not possible - start a new session"; return; }
        await RunAsync(() => clock.Seek(targetUs), heavy: true);
    }

    private async Task RunAsync(Func<ClockResult> op, bool heavy, string rejected = "Jumping back is not possible - start a new session")
    {
        _busy = true;
        try
        {
            Notice = "";
            ClockResult r;
            for (var guard = 0; ; guard++)
            {
                r = heavy ? await Task.Run(op) : op();
                if (r.Status != AdvanceStatus.Waiting || guard > 2000) break;
                LoadingText = "Loading ticks…"; IsLoading = true;
                var pending = r;
                await Task.Run(pending.LoadPending);
            }
            IsLoading = false;
            if (r.Status == AdvanceStatus.End) Notice = "End of archive";
            else if (r.Status == AdvanceStatus.Rejected) Notice = rejected;
            AfterAdvance();
            SaveCursor();
        }
        catch (Exception ex) { CrashLog.Write("Replay step", ex); Notice = "Replay error: " + ex.Message; IsLoading = false; }
        finally { _busy = false; _last = _sw.Elapsed; }
    }

    // ───────────────────────── klawisze ─────────────────────────
    /// <summary>Spacja = play/pauza, → = następny tick (TRZYMANA → = odtwarzanie z wybraną prędkością, dopóki trzymasz),
    /// Shift+→ = następna świeca. Zwraca true, jeśli klawisz obsłużono.</summary>
    public bool HandleKey(Key key, ModifierKeys mods, bool isRepeat = false)
    {
        if (Dialog is not null || _clock is null) return false;
        if ((mods & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return false;
        switch (key)
        {
            case Key.Space: if (!isRepeat) TogglePlay(); return true;
            case Key.Left when isRepeat: BeginHold(back: true); return true;
            case Key.Left: _ = StepBackAsync(); return true;
            case Key.Right when (mods & ModifierKeys.Shift) != 0: _ = StepAsync(true); return true;
            case Key.Right when isRepeat: BeginHold(back: false); return true;
            case Key.Right: _ = StepAsync(false); return true;
            default: return false;
        }
    }

    /// <summary>Puszczenie → kończy odtwarzanie „na przytrzymanie”.</summary>
    public bool HandleKeyUp(Key key)
    {
        if (!_holding || key != (_holdBack ? Key.Left : Key.Right)) return false;
        EndHold();
        return true;
    }

    private void BeginHold(bool back)
    {
        if (_holding || _clock is null || (!back && _clock.AllAtEnd) || (back && _clock.TimeUs <= BackFloorUs)) return;
        if (back) Pause(save: false);
        _holding = true; _holdBack = back;
        _last = _sw.Elapsed;
    }

    /// <summary>Kończy przytrzymanie (puszczony klawisz albo okno straciło fokus) i zapisuje kursor.</summary>
    public void EndHold()
    {
        if (!_holding) return;
        _holding = false; _holdBack = false;
        SaveCursor();
    }
}
