using System.Collections.ObjectModel;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using System.Windows;

namespace VdReplay.App;

/// <summary>
/// Wszystkie panele aplikacji: wykresy (świece, TPO), panele bez wykresu (Watchlist…), okna obszaru roboczego (prostokąty, Bind, Group, odpięte),
/// aktywny wykres. Model okien: <see cref="PanelLayout"/>. Nie zna widoków — okna rysuje <see cref="Views.PanelAreaView"/>, odpięte
/// <see cref="PanelWindowManager"/>, silnikami replaya zajmuje się <see cref="ReplayViewModel"/>.
/// </summary>
public sealed class ChartWorkspace : ObservableBase
{
    private readonly ChartDataService? _svc;
    private readonly AppSettings? _settings;
    private readonly List<string> _custom = [];
    private ChartViewModel? _active;
    private CancellationTokenSource? _prefetch;
    private string _background = "", _timeText = "";

    public ChartWorkspace(ChartDataService? svc = null, AppSettings? settings = null)
    {
        _svc = svc; _settings = settings;
        Trading = new TradingHub(this, settings);
        var st = settings?.Workspace ?? ChartLayoutState.Default(settings?.ChartSymbol ?? "MNQ", settings?.ChartInterval ?? "5m", settings?.ChartSession ?? "ETH");
        _custom.AddRange(settings?.CustomIntervals ?? []);
        _co = settings is null ? new ChartOptions() : settings.Chart ??= new ChartOptions();
        _co.Normalize();
        ApplyState(st, quiet: true);
        MarketTime.DisplayChanged += OnZoneChanged;
        if (settings is not null) VdReplay.App.Views.CrosshairHub.Mode = settings.CrosshairSync;
        CycleCrosshairCommand = new RelayCommand(CycleCrosshair);
    }

    // ───────────────────────── zębatka wspólny celownik ─────────────────────────
    public string CrosshairText => VdReplay.App.Views.CrosshairHub.Mode switch { CrosshairSync.Off => "Off", CrosshairSync.Time => "Time", _ => "Time + price" };
    public System.Windows.Input.ICommand CycleCrosshairCommand { get; }

    /// <summary>zębatka „Sync crosshair”: Off → Time → Time + price (ten sam symbol) → Off.</summary>
    public void CycleCrosshair() => SetCrosshair((CrosshairSync)(((int)VdReplay.App.Views.CrosshairHub.Mode + 1) % 3));

    /// <summary>Tryb wspólnego celownika (ustawienia → Windows &amp; workspaces).</summary>
    public void SetCrosshair(CrosshairSync m)
    {
        VdReplay.App.Views.CrosshairHub.SetMode(m);
        if (_settings is not null) _settings.CrosshairSync = m;
        Raise(nameof(CrosshairText));
        Changed?.Invoke();
    }

    // ───────────────────────── zębatka strefa czasu wykresu ─────────────────────────
    /// <summary>Napis w zębatka: wybrana strefa albo „System (Prague)”.</summary>
    public string TimeZoneText => MarketTime.DisplayId is null ? $"System ({MarketTime.DisplayLabel})" : MarketTime.DisplayLabel;

    /// <summary>Wybór strefy z zębatka (null = strefa systemu): zapis w ustawieniach, wszystkie widoki przeliczają się na żywo.</summary>
    public void SetTimeZone(string? id)
    {
        if (_settings is not null) _settings.ChartTimeZone = id;
        MarketTime.SetDisplay(id);
        Raise(nameof(TimeZoneText));
        Changed?.Invoke();
    }

    /// <summary>Strefa zmieniona: wykresy przeliczają zakresy History (kalendarz strefy) i przerysowują oś, separatory, etykiety.</summary>
    private void OnZoneChanged()
    {
        foreach (var c in Charts) { c.HistoryChangedElsewhere(); c.NotifyFrame(); }
        Raise(nameof(TimeZoneText));
    }

    public ObservableCollection<ChartViewModel> Charts { get; } = [];
    /// <summary>Symulator zleceń (SIM) bieżącej sesji — Trade panel, DOM, linie na wykresach, historia.</summary>
    public TradingHub Trading { get; }
    public ChartViewModel Active => _active!;
    public IReadOnlyList<string> CustomIntervals => _custom;
    /// <summary>Czas sesji T (µs epoch UTC), 0 poza sesją — dla paneli bez wykresu (Watchlist).</summary>
    public long TimeUs { get; internal set; }
    /// <summary>Ticki replaya symbolu (nazwa UI) — te same dni w pamięci co wykres; null = brak (DOM Surface: transakcje i wolumen).</summary>
    internal Func<string, VdReplay.Core.Replay.ITickDayProvider?>? TickProvider { get; set; }
    internal ChartDataService? Data => _svc;
    /// <summary>Silnik replaya jest w tej chwili ruszany z wątku roboczego (skok, cofnięcie, otwarcie) — nie wolno wtedy dokładać do niego historii; podpina replay.</summary>
    internal Func<bool>? EngineBusy { get; set; }
    /// <summary>Tryb zrzutów: panele wczytują dane synchronicznie.</summary>
    internal bool SyncLoads { get; set; }
    /// <summary>Okno potwierdzenia (tytuł, treść, przycisk, akcja) — podpina powłoka; null = bez pytania.</summary>
    public Action<string, string, string, Action>? Confirm { get; set; }
    /// <summary>Menu PPM wykresu „Replay to this date” (µs) — podpina powłoka (replay); null = brak replaya.</summary>
    public Func<long, Task>? ReplayTo { get; set; }

    /// <summary>Menu PPM „Hide marks on bars”: strzałki wejść / wyjść trade'ów ukryte na wszystkich wykresach (globalnie, settings.json).</summary>
    public bool HideTradeMarks
    {
        get => _settings?.HideTradeMarks ?? _hideMarks;
        set
        {
            if (HideTradeMarks == value) return;
            if (_settings is not null) _settings.HideTradeMarks = value; else _hideMarks = value;
            Trading.TouchSettings();   // wykresy przerysowują warstwę trade'ów, ustawienia idą do zapisu
        }
    }
    private bool _hideMarks;
    /// <summary>Panel (np. Watchlist) prosi o zmianę symbolu aktywnego wykresu.</summary>
    public event Action<string>? SymbolRequested;
    internal void RequestSymbol(string symbol) => SymbolRequested?.Invoke(symbol);
    /// <summary>Stan panelu bez wykresu zmienił się (lista symboli) — do zapisu.</summary>
    internal void PanelTouched() => Changed?.Invoke();
    /// <summary>Czas replaya (PL) — pokazywany także w odpiętych oknach.</summary>
    public string TimeText { get => _timeText; internal set => Set(ref _timeText, value); }

    /// <summary>Zmiana wartej zapisu (układ, symbol, interwał, odpięcie, geometria okna, aktywny wykres).</summary>
    public event Action? Changed;
    /// <summary>Zmiana, która wymaga przebudowy okien (nowy/zamknięty panel, odpięcie, Bind, Group, maksymalizacja, zakładka).</summary>
    public event Action? LayoutChanged;
    public event Action? ActiveChanged;
    public event Action<ChartViewModel>? ChartAdded;
    public event Action<ChartViewModel>? ChartRemoved;

    // ───────────────────────── stan ↔ ustawienia / sesja ─────────────────────────
    public ChartLayoutState ToState()
    {
        var st = new ChartLayoutState
        {
            Charts = Charts.Select(c => c.ToSpec()).ToList(), Drawings = _drawings.Any ? _drawings.Clone() : null,
            Windows = _windows.Select(w => w.Clone()).ToList(),
            Panels = _extras.Values.Select(p => p.ToSpec()).ToList(),
        };
        st.Active = _active is null ? 0 : Math.Max(0, Charts.IndexOf(_active));
        return st;
    }

    /// <summary>Zastępuje wszystkie wykresy zapisanym układem (otwarcie sesji, start aplikacji). Poprzednie wykresy znikają (ich okna się zamykają).</summary>
    public void ApplyState(ChartLayoutState state, bool quiet = false)
    {
        var st = state.Clone();
        st.Normalize();
        foreach (var old in Charts.ToList()) { Charts.Remove(old); old.Owner = null; if (!quiet) ChartRemoved?.Invoke(old); }
        foreach (var p in _extras.Values) p.Dispose();
        _extras.Clear();
        _drawings = st.Drawings?.Clone() ?? new VdReplay.Core.Drawing.DrawingSet();
        foreach (var spec in st.Charts)
        {
            var c = new ChartViewModel(_svc, _settings, spec, _custom) { Owner = this, Id = spec.Id };
            WireChart(c);
            Charts.Add(c);
        }
        foreach (var ps in st.Panels ?? []) _extras[ps.Id] = PanelViewModel.Create(this, ps);
        _windows = st.Windows ?? [];
        SyncDetached();
        _active = Charts[Math.Clamp(st.Active, 0, Charts.Count - 1)];
        BindHistory(_active);
        foreach (var c in Charts) { c.BindHistory(_hg!); c.BindOptions(_co); }
        PowerPresetStore.EnsureLoaded(Charts.OrderBy(c => c != _active));   // pierwsze uruchomienie: bieżąca konfiguracja (aktywnego wykresu najpierw) = preset domyślny
        foreach (var c in Charts) c.AutoPickPowerPreset(force: true);
        foreach (var c in Charts) { c.IsActive = c == _active; c.RaiseLayoutState(); }
        Raise(nameof(Active));
        if (quiet) return;
        foreach (var c in Charts) ChartAdded?.Invoke(c);
        LayoutChanged?.Invoke(); ActiveChanged?.Invoke(); Changed?.Invoke();
    }

    // ───────────────────────── rysunki ─────────────────────────
    private VdReplay.Core.Drawing.DrawingSet _drawings = new();
    private VdReplay.Core.Drawing.DrawingPrefs? _dp;

    /// <summary>Rysunki sesji per symbol (zapis w układzie: sesja replaya albo settings.json).</summary>
    public VdReplay.Core.Drawing.DrawingSet Drawings => _drawings;

    /// <summary>Ustawienia narzędzi rysowania (globalne, settings.json).</summary>
    public VdReplay.Core.Drawing.DrawingPrefs DrawingPrefs
    {
        get
        {
            if (_dp is null) { _dp = _settings is null ? new() : _settings.Drawing ??= new(); _dp.Normalize(); }
            return _dp;
        }
    }

    /// <summary>Rysunki zmienił jeden wykres: pozostałe wykresy tego symbolu przerysowują się, układ idzie do zapisu.</summary>
    internal void DrawingsTouched(ChartViewModel source)
    {
        foreach (var c in Charts) if (c != source && c.Instrument == source.Instrument) c.DrawingsChangedElsewhere();
        Changed?.Invoke();
    }

    internal void DrawingPrefsTouched()
    {
        foreach (var c in Charts) c.DrawingsChangedElsewhere();
        Changed?.Invoke();
    }

    private string _histSig = "";
    private HistoryGlobals? _hg;
    private readonly ChartOptions _co;
    /// <summary>Globalne ustawienia wykresu (m.in. lista sesji — rozkład Account performance po sesji).</summary>
    internal ChartOptions ChartOptions => _co;
    /// <summary>Panel News z włączonymi znacznikami na wykresie (pierwszy taki) — wykresy rysują pionowe kreski zdarzeń wysokiej ważności.</summary>
    internal NewsViewModel? NewsMarkers => _extras.Values.OfType<NewsViewModel>().FirstOrDefault(n => n.Markers);
    /// <summary>Przerysowanie wszystkich wykresów (np. przełączone znaczniki News).</summary>
    internal void RedrawCharts() { foreach (var c in Charts) c.NotifyFrame(); }

    /// <summary>Ustawienia wykresu (globalne) zmienione na jednym wykresie: pozostałe się przerysowują, ustawienia idą do zapisu.</summary>
    internal void OptionsTouched(ChartViewModel source)
    {
        foreach (var c in Charts) if (c != source) c.OptionsChangedElsewhere();
        Changed?.Invoke();
    }

    /// <summary>Migracja: gdy ustawienia nie mają jeszcze globalnego History, bierze je raz z podanego (aktywnego) wykresu.</summary>
    private void BindHistory(ChartViewModel source)
    {
        _hg = _settings is null ? _hg ?? HistoryGlobals.From(source.Footprint, source.Va, source.Indicators)
                                : _settings.History ??= HistoryGlobals.From(source.Footprint, source.Va, source.Indicators);
        _histSig = _hg.Signature();
    }

    /// <summary>Wykres zmienił ustawienia narzędzi: jeśli ruszyło się globalne History, pozostałe wykresy się odświeżają i ustawienia idą do zapisu.</summary>
    internal void HistoryTouched(ChartViewModel source)
    {
        if (_hg is not { } g) return;
        var sig = g.Signature();
        if (sig == _histSig) return;
        _histSig = sig;
        foreach (var c in Charts) if (c != source) c.HistoryChangedElsewhere();
        Changed?.Invoke();
    }

    /// <summary>Presety Big trades zmienione na jednym wykresie (albo w oknie ustawień): pozostałe wykresy je wczytują od nowa, ustawienia idą do zapisu.</summary>
    internal void PowerPresetsTouched(ChartViewModel? source)
    {
        foreach (var c in Charts) if (c != source) c.ReloadPowerPreset();
        Changed?.Invoke();
    }

    private void WireChart(ChartViewModel c) => c.ViewParamsChanged += () => { Changed?.Invoke(); };

    /// <summary>Workspace globalny (lista workspace'ów w ustawieniach): otwarcie sesji bierze okna z bieżącego układu, a z sesji rysunki i symbole.</summary>
    public bool UseGlobalWorkspace { get; set; }

    /// <summary>Układ do otwarcia sesji (patrz <see cref="PanelLayout.ForSession"/>); bez workspace'ów globalnych — układ zapisany w sesji.</summary>
    internal ChartLayoutState LayoutForSession(ChartLayoutState session) => UseGlobalWorkspace ? PanelLayout.ForSession(ToState(), session) : session;

    public void ApplyTo(AppSettings s)
    {
        _active?.ApplyLegacyTo(s);
        s.Workspace = ToState();
        if (s.Workspaces?.FirstOrDefault(w => w.Name == s.ActiveWorkspace) is { } cur && !string.Equals(cur.Name, WorkspaceList.DefaultName, StringComparison.OrdinalIgnoreCase))
        { cur.Layout = s.Workspace.Clone(); cur.Layout.Drawings = null; }   // bieżący workspace zapisuje się sam — poza „Default” (wzorzec, zmiany idą do kopii)
        s.CustomIntervals = [.._custom];
    }

    // ───────────────────────── aktywny wykres ─────────────────────────
    private int _activePanel;

    /// <summary>Ostatnio kliknięty panel (wykres albo panel bez wykresu) — na nim rysuje wspólny pasek rysunków.</summary>
    public int ActivePanelId => _activePanel != 0 && PanelOf(_activePanel) is not null ? _activePanel : _active?.Id ?? 0;
    public object? ActivePanel => PanelOf(ActivePanelId);
    public event Action? ActivePanelChanged;

    /// <summary>Klik w panel: aktywny panel (wykres = też aktywny wykres; panel bez wykresu nie zmienia aktywnego wykresu).</summary>
    public void SetActivePanel(int id)
    {
        if (ChartOf(id) is { } c) { SetActive(c); return; }
        if (!_extras.ContainsKey(id) || _activePanel == id) return;
        _activePanel = id;
        foreach (var x in Charts) x.RaiseLayoutState();
        foreach (var p in _extras.Values) p.IsActive = p.Id == id;
        ActivePanelChanged?.Invoke();
    }

    public void SetActive(ChartViewModel c)
    {
        if (!Charts.Contains(c)) return;
        if (_activePanel != c.Id)
        {
            _activePanel = c.Id;
            foreach (var p in _extras.Values) p.IsActive = false;
            foreach (var x in Charts) x.RaiseLayoutState();
            ActivePanelChanged?.Invoke();
        }
        if (_active == c) return;
        _active = c;
        foreach (var x in Charts) x.IsActive = x == c;
        Raise(nameof(Active));
        ActiveChanged?.Invoke(); Changed?.Invoke();
    }

    // ───────────────────────── okna paneli ─────────────────────────
    private List<PanelNode> _windows = [];
    private readonly Dictionary<int, PanelViewModel> _extras = [];

    /// <summary>Okna obszaru roboczego (najwyższy poziom; Bind i Group mają dzieci). Zmieniać tylko metodami poniżej.</summary>
    public IReadOnlyList<PanelNode> Windows => _windows;
    /// <summary>Panele inne niż wykresy (Watchlist, Time &amp; Sales) po Id.</summary>
    public IReadOnlyDictionary<int, PanelViewModel> Extras => _extras;
    /// <summary>Rozmiar obszaru roboczego w pikselach (podaje widok) — do minimalnych rozmiarów i kaskady nowych okien.</summary>
    public Size AreaSize { get; set; } = new(1400, 760);

    /// <summary>Panel o danym Id: <see cref="ChartViewModel"/> albo <see cref="PanelViewModel"/>; null = nie ma.</summary>
    public object? PanelOf(int id) => (object?)Charts.FirstOrDefault(c => c.Id == id) ?? (_extras.TryGetValue(id, out var p) ? p : null);
    public ChartViewModel? ChartOf(int id) => Charts.FirstOrDefault(c => c.Id == id);
    public string TitleOf(int id) => PanelOf(id) switch { ChartViewModel c => c.Title, PanelViewModel p => p.Title, _ => "" };

    /// <summary>Okno najwyższego poziomu, w którym stoi panel.</summary>
    public PanelNode? TopOf(int id) => PanelLayout.TopOf(_windows, id);
    public PanelNode? TopOf(ChartViewModel c) => TopOf(c.Id);

    /// <summary>Wykresy w obszarze głównego okna (nie odpięte), od spodu do wierzchu.</summary>
    public List<ChartViewModel> Attached => Charts.Where(c => !c.Detached).OrderBy(c => TopOf(c)?.Z ?? 0).ToList();

    private int NextPanelId() => Math.Max(Charts.Select(c => c.Id).DefaultIfEmpty(0).Max(), _extras.Keys.DefaultIfEmpty(0).Max()) + 1;

    /// <summary>Minimalny rozmiar okna i przesunięcie kaskady w ułamkach obszaru.</summary>
    private (double MinW, double MinH, double Dx, double Dy) Frac()
    {
        var w = Math.Max(200, AreaSize.Width); var h = Math.Max(150, AreaSize.Height);
        return (Math.Min(1, 360 / w), Math.Min(1, 220 / h), 24 / w, 24 / h);
    }

    private PanelNode PlaceNew(int id)
    {
        var (mw, mh, dx, dy) = Frac();
        foreach (var w in _windows) w.Maximized = false;   // nowy panel ma być widoczny
        return PanelLayout.Place(_windows, id, mw, mh, dx, dy, Math.Max(0.5, mw), Math.Max(0.5, mh));
    }

    /// <summary>Po zmianie układu: wykresy wiedzą, czy są odpięte (karta pokazuje wtedy przycisk powrotu).</summary>
    private void SyncDetached()
    {
        foreach (var c in Charts) c.Detached = TopOf(c)?.Detached ?? false;
    }

    private void Structure()
    {
        SyncDetached();
        RefreshChartStates();
        LayoutChanged?.Invoke(); Changed?.Invoke();
    }

    public bool CanAddPanel => Charts.Count + _extras.Count < ChartLayouts.MaxCharts;
    public string LimitText => $"Limit of {ChartLayouts.MaxCharts} panels reached — close a panel first";

    private ChartViewModel NewChart(ChartSpec spec)
    {
        var c = new ChartViewModel(_svc, _settings, spec, _custom) { Owner = this, Id = spec.Id };
        WireChart(c);
        if (_hg is { } hg) c.BindHistory(hg);
        c.BindOptions(_co);
        PowerPresetStore.EnsureLoaded(Charts.Append(c));
        c.AutoPickPowerPreset(force: true);
        Charts.Add(c);
        return c;
    }

    private ChartSpec CloneActiveSpec()
    {
        var a = (_active ?? Charts[0]).ToSpec();
        a.Detached = false; a.Slot = -1; a.Left = a.Top = a.Width = a.Height = null; a.Maximized = false;
        if (a.IsTpo) { a.Kind = null; a.Tpo = null; a.TpoLayout = null; a.Interval = "5m"; }   // nowy wykres z aktywnego panelu TPO = zwykły wykres
        if (_settings?.FootprintDefaults is { } fd) { a.Footprint = fd.Clone(); a.Footprint.Enabled = false; }   // „domyślne dla nowych”
        return a;
    }

    /// <summary>Kafelek „Chart”: nowy wykres (kopia aktywnego) w pierwszym wolnym miejscu albo kaskadą. null = limit paneli.</summary>
    public ChartViewModel? AddChart()
    {
        if (!CanAddPanel) return null;
        var spec = CloneActiveSpec(); spec.Id = NextPanelId();
        var c = NewChart(spec);
        PlaceNew(c.Id);
        FinishAdd(c);
        return c;
    }

    /// <summary>Kafelek „TPO Chart”: panel TPO z symbolem i sesją aktywnego wykresu. null = limit paneli.</summary>
    public ChartViewModel? AddTpoChart()
    {
        if (!CanAddPanel) return null;
        var src = (_active ?? Charts[0]).ToSpec();
        var tpo = new VdReplay.Core.Tpo.TpoSettings();
        var spec = new ChartSpec { Id = NextPanelId(), Symbol = src.Symbol, Mode = src.Mode, Kind = ChartSpec.KindTpo, Tpo = tpo, Interval = tpo.BuildInterval.Label };
        var c = NewChart(spec);
        PlaceNew(c.Id);
        FinishAdd(c);
        return c;
    }

    /// <summary>Panel bez wykresu (Watchlist; Time &amp; Sales na razie jako zaślepka). null = limit paneli.</summary>
    public PanelViewModel? AddExtra(string kind)
    {
        if (!CanAddPanel) return null;
        var p = PanelViewModel.Create(this, new PanelSpec { Id = NextPanelId(), Kind = kind });
        _extras[p.Id] = p;
        PlaceNew(p.Id);
        Structure();
        return p;
    }

    private void FinishAdd(ChartViewModel c)
    {
        SyncDetached();
        RefreshChartStates();
        ChartAdded?.Invoke(c);
        SetActive(c);
        LayoutChanged?.Invoke(); Changed?.Invoke();
    }

    // ───────────────────────── okna: ruch, rozmiar, z-order ─────────────────────────
    /// <summary>Okno puszczone po przesunięciu / zmianie rozmiaru: nowy prostokąt (ułamki obszaru) do zapisu — bez przebudowy widoku.</summary>
    public void CommitRect(PanelNode top, PRect r)
    {
        if (!_windows.Contains(top)) return;
        top.Rect = r; top.Maximized = false;
        Changed?.Invoke();
    }

    /// <summary>Klik w okno: na wierzch (z-order do zapisu, bez przebudowy).</summary>
    public void BringToFront(PanelNode top)
    {
        if (!_windows.Contains(top) || _windows.Max(w => w.Z) == top.Z) return;
        PanelLayout.BringToFront(_windows, top);
        Changed?.Invoke();
    }

    /// <summary>Maksymalizacja w obszarze (ponowny klik przywraca).</summary>
    public void ToggleMaximize(PanelNode top)
    {
        if (!_windows.Contains(top)) return;
        var max = !top.Maximized;
        foreach (var w in _windows) w.Maximized = false;
        top.Maximized = max;
        if (max) PanelLayout.BringToFront(_windows, top);
        Structure();
    }

    // ───────────────────────── odpinanie ─────────────────────────
    /// <summary>Okno do osobnego okna Windows (Bind i Group w całości).</summary>
    public bool Detach(PanelNode top)
    {
        if (!_windows.Contains(top) || top.Detached) return false;
        top.Detached = true; top.Maximized = false;
        Structure();
        return true;
    }

    /// <summary>Powrót odpiętego okna do obszaru (na swój prostokąt, na wierzch).</summary>
    public bool Pin(PanelNode top)
    {
        if (!_windows.Contains(top) || !top.Detached) return false;
        top.Detached = false; top.WinMaximized = false;
        PanelLayout.BringToFront(_windows, top);
        Structure();
        return true;
    }

    public bool Detach(ChartViewModel c) => TopOf(c) is { } t && Detach(t);
    public bool Pin(ChartViewModel c) => TopOf(c) is { } t && Pin(t);

    /// <summary>Wykres można zamknąć, gdy zostanie jeszcze co najmniej jeden wykres (aktywny wykres jest zawsze).</summary>
    public bool CanRemove(ChartViewModel c) => Charts.Count >= 2;

    /// <summary>Zamyka panel (wykres albo inny); z Groupy / Binda znika tylko on.</summary>
    public bool RemovePanel(int id)
    {
        if (ChartOf(id) is { } c) return Remove(c);
        if (!_extras.Remove(id, out var p)) return false;
        p.Dispose();
        PanelLayout.Remove(_windows, id);
        Structure();
        return true;
    }

    public bool Remove(ChartViewModel c)
    {
        if (!CanRemove(c)) return false;
        var wasActive = c == _active;
        Charts.Remove(c);
        PanelLayout.Remove(_windows, c.Id);
        c.Owner = null;
        if (wasActive) { _active = Attached.LastOrDefault() ?? Charts[0]; foreach (var x in Charts) x.IsActive = x == _active; Raise(nameof(Active)); }
        ChartRemoved?.Invoke(c);
        SyncDetached();
        RefreshChartStates();
        if (wasActive) ActiveChanged?.Invoke();
        LayoutChanged?.Invoke(); Changed?.Invoke();
        return true;
    }

    /// <summary>Czy zamknięcie całego okna (Bind / Group) jest możliwe — musi zostać co najmniej jeden wykres poza nim.</summary>
    public bool CanCloseWindow(PanelNode top) => top.PanelIds().Count(id => ChartOf(id) is not null) < Charts.Count;

    /// <summary>Zamyka całe okno (wszystkie panele w środku). false = zostałby zero wykresów.</summary>
    public bool CloseWindow(PanelNode top)
    {
        if (!CanCloseWindow(top)) return false;
        foreach (var id in top.PanelIds().ToList()) RemovePanel(id);
        return true;
    }

    /// <summary>Okno odpiętego panelu poruszono (pozycja/rozmiar zmieniły się) — do zapisu.</summary>
    public void GeometryChanged() => Changed?.Invoke();

    // ───────────────────────── Bind i Group ─────────────────────────
    /// <summary>Bind z okien (min. 2): jedno okno, dzieci zachowują położenie (marginesy %). null = za mało okien.</summary>
    public PanelNode? CreateBind(IEnumerable<PanelNode> tops)
    {
        foreach (var w in _windows) w.Maximized = false;
        var b = PanelLayout.CreateBind(_windows, tops);
        if (b is not null) Structure();
        return b;
    }

    public void Unbind(PanelNode bind)
    {
        if (PanelLayout.Unbind(_windows, bind).Count > 0) Structure();
    }

    /// <summary>Upuszczenie okna na nagłówek innego: zakładki.</summary>
    public PanelNode? Group(PanelNode target, PanelNode source)
    {
        var g = PanelLayout.Group(_windows, target, source);
        if (g is not null) Structure();
        return g;
    }

    /// <summary>Zakładka wyjęta poza okno: osobne okno w podanym miejscu (ułamki obszaru).</summary>
    public PanelNode? Ungroup(int id, PRect r)
    {
        var n = PanelLayout.Ungroup(_windows, id, r);
        if (n is not null) Structure();
        return n;
    }

    public void SelectTab(PanelNode group, int tab)
    {
        if (!group.IsGroup || tab < 0 || tab >= group.Children!.Count || group.Tab == tab) return;
        group.Tab = tab;
        if (ChartOf(group.Children[tab].Id) is { } c) SetActive(c);
        LayoutChanged?.Invoke(); Changed?.Invoke();
    }

    /// <summary>Rozdzielacz w Bindzie puszczony: proporcje dzieci do zapisu.</summary>
    public void BindResized() => Changed?.Invoke();

    private void RefreshChartStates() { foreach (var c in Charts) c.RaiseLayoutState(); }

    // ───────────────────────── interwały własne (wspólne dla wykresów) ─────────────────────────
    internal void CustomIntervalAdded(ChartInterval iv, ChartViewModel from)
    {
        if (!_custom.Contains(iv.Label)) _custom.Add(iv.Label);
        foreach (var c in Charts.Where(c => c != from)) c.EnsureChip(iv);
    }

    internal void CustomIntervalRemoved(ChartInterval iv, ChartViewModel from)
    {
        _custom.Remove(iv.Label);
        foreach (var c in Charts.Where(c => c != from)) c.DropChip(iv);
    }

    // ───────────────────────── klatki replaya ─────────────────────────
    internal void NotifyFrame() { foreach (var c in Charts) c.NotifyFrame(); foreach (var p in _extras.Values) p.NotifyFrame(); }
    public bool AnyRebuilding => Charts.Any(c => c.IsRebuilding);

    // ───────────────────────── budowa cache pozostałych symboli w tle ─────────────────────────
    /// <summary>Tekst „Building … cache” pokazuje tylko pierwszy wykres głównego okna.</summary>
    internal string BackgroundFor(ChartViewModel c) => Attached.FirstOrDefault() == c ? _background : "";

    internal void ChartLoaded() => _ = PrefetchOthersAsync();

    private async Task PrefetchOthersAsync()
    {
        if (_svc is null) return;
        _prefetch?.Cancel();
        var cts = _prefetch = new CancellationTokenSource();
        var ct = cts.Token;
        var inUse = Charts.Select(c => c.Instrument).ToHashSet();
        foreach (var other in Instrument.All.Where(i => !inUse.Contains(i)))
        {
            if (ct.IsCancellationRequested) return;
            var progress = new Progress<BuildProgress>(p =>
            {
                if (ct.IsCancellationRequested) return;
                SetBackground(p.Total > 0 ? $"Building {other.DataName} cache… {p.Done}/{p.Total}" : "");
            });
            try { await Task.Run(() => _svc.EnsureCache(other, progress, ct), ct); }
            catch (OperationCanceledException) { SetBackground(""); return; }
            catch (Exception ex) { CrashLog.Write("Prefetch " + other.DataName, ex); }
        }
        SetBackground("");
    }

    private void SetBackground(string text)
    {
        if (_background == text) return;
        _background = text;
        foreach (var c in Charts) c.RaiseLayoutState();
    }
}
