using System.Collections.ObjectModel;
using System.Windows.Input;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Drawing;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

public sealed class ChipItem(string label, object value, bool isCustom = false) : ObservableBase
{
    private bool _selected;
    public string Label { get; } = label;
    public object Value { get; } = value;
    /// <summary>Własny interwał użytkownika (prawy klik = usuń).</summary>
    public bool IsCustom { get; } = isCustom;
    public string? Hint => IsCustom ? "Right-click to remove" : null;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

public sealed class ParamCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}

/// <summary>Stan jednego wykresu: symbol, interwał, ETH/RTH, dane M1 i świece; ładowanie/budowa cache w tle z postępem. Wykresów może być kilka (<see cref="ChartWorkspace"/>).</summary>
public sealed class ChartViewModel : ObservableBase
{
    private readonly ChartDataService? _svc;
    private Instrument _inst = Instrument.ByUiName(null);
    private ChartInterval _interval = ChartInterval.M5;
    private SessionMode _mode = SessionMode.Eth;
    private M1Bar[] _m1 = [];
    private Candle[] _candles = [];
    private bool _startLogged;
    private int _loadGen;
    private int _aggGen;
    private string _status = "";
    private double _progress;
    private bool _hasProgress;
    private ReplayEngine? _engine;
    private ReplayEngine? _vtPreview;      // podgląd świec V/T poza sesją replaya: silnik z kursorem na końcu ticków (tylko do świec; wykres traktuje to jak zwykłą historię)
    private bool _olderBusy;
    private long _vtPrevGen;
    private bool _rebuilding;
    private bool _detached, _active;
    private int _slot;
    private Views.ChartCardView? _card;
    private FootprintSettings _footprint = new();
    private IndicatorSettings _indicators = new();
    private bool _vaToolbar = true;
    private VaSettings _va = new();
    private FootprintFeed? _feed;
    private Instrument? _feedInst;
    private readonly AppSettings? _appSettings;
    private HistoryGlobals? _hist;

    /// <param name="spec">Zapisany wykres (symbol/interwał/sesja/miejsce); null = z ustawień (jeden wykres, stary format).</param>
    /// <param name="customIntervals">Własne interwały do pokazania jako chipy; null = z ustawień.</param>
    public ChartViewModel(ChartDataService? svc = null, AppSettings? settings = null, ChartSpec? spec = null, IEnumerable<string>? customIntervals = null)
    {
        _svc = svc; _appSettings = settings;
        if (spec is not null)
        {
            spec.MigrateLegacy();   // stare zapisy: Profile levels / Flow map z Va do wskaźników
            _footprint = spec.Footprint?.Clone() ?? new FootprintSettings();
            _footprint.Normalize();
            _indicators = spec.Indicators?.Clone() ?? new IndicatorSettings();
            _indicators.Normalize();
            _vaToolbar = spec.VaToolbar;
            _drawingsHidden = spec.DrawingsHidden;
            _va = spec.Va?.Clone() ?? new VaSettings();
            _va.Normalize();
            _inst = Instrument.ByUiName(spec.Symbol);
            _interval = ChartIntervalExtensions.Parse(spec.Interval);
            if (spec.IsTpo)
            {
                _tpo = spec.Tpo?.Clone() ?? new VdReplay.Core.Tpo.TpoSettings();
                _tpo.Normalize();
                _tpoLayout = spec.TpoLayout?.Clone() ?? new VdReplay.Core.Tpo.TpoLayout();
                _tpoLayout.Normalize();
                _interval = _tpo.BuildInterval;
            }
            _mode = spec.SessionMode;
            _detached = spec.Detached; _slot = spec.Slot;
            Left = spec.Left; Top = spec.Top; Width = spec.Width; Height = spec.Height; Maximized = spec.Maximized;
        }
        else if (settings is not null)
        {
            _inst = Instrument.ByUiName(settings.ChartSymbol);
            _interval = ChartIntervalExtensions.Parse(settings.ChartInterval);
            _mode = string.Equals(settings.ChartSession, "RTH", StringComparison.OrdinalIgnoreCase) ? SessionMode.Rth : SessionMode.Eth;
        }
        foreach (var i in ChartInterval.Presets) Intervals.Add(new ChipItem(i.Label, i));
        foreach (var lbl in customIntervals ?? settings?.CustomIntervals ?? [])
            if (ChartInterval.TryParse(lbl, out var ci, out _) && !ci.IsPreset && Intervals.All(c => (ChartInterval)c.Value != ci))
                Intervals.Add(new ChipItem(ci.Label, ci, isCustom: true));
        if (Intervals.All(c => (ChartInterval)c.Value != _interval)) Intervals.Add(new ChipItem(_interval.Label, _interval, isCustom: !_interval.IsPreset));
        Sessions.Add(new ChipItem("ETH", SessionMode.Eth));
        Sessions.Add(new ChipItem("RTH", SessionMode.Rth));
        SyncChips();
        SetIntervalCommand = new ParamCommand(o => { if (o is ChartInterval i) _ = SetIntervalAsync(i); });
        SetSessionCommand = new ParamCommand(o => { if (o is SessionMode m) _ = SetSessionAsync(m); });
    }

    /// <summary>Układ wykresów, do którego należy ten wykres (null = wykres samodzielny, np. w testach).</summary>
    public ChartWorkspace? Owner { get; internal set; }
    public int Id { get; internal set; }
    /// <summary>Widok karty tego wykresu — jeden na wykres, przenoszony między głównym oknem a odpiętym (zachowuje przybliżenie i przesuw).</summary>
    internal Views.ChartCardView Card => _card ??= new Views.ChartCardView { DataContext = this };

    /// <summary>Wykres jest w osobnym oknie (true) albo w slocie głównego okna (false).</summary>
    public bool Detached { get => _detached; internal set { if (Set(ref _detached, value)) RaiseLayoutState(); } }
    public int Slot { get => _slot; internal set => Set(ref _slot, value); }
    /// <summary>Ostatnio kliknięty wykres (przyjmuje symbol z listy po lewej, krok „świeca”, godziny RTH przeskoku).</summary>
    public bool IsActive { get => _active; internal set { if (Set(ref _active, value)) Raise(nameof(ShowActiveEdge)); } }
    /// <summary>Obwódka aktywnego wykresu — tylko gdy wykresów jest więcej niż jeden.</summary>
    public bool ShowActiveEdge => _active && (Owner?.ActivePanelId ?? Id) == Id && (Owner?.Windows.Sum(w => w.PanelIds().Count()) ?? 1) > 1;
    public bool IsAttached => !_detached;
    public bool CanDetach => !_detached;
    public bool CanClose => Owner is { } o && o.CanRemove(this);
    public string DetachTip => "Open in a separate window";

    /// <summary>Pozycja i rozmiar odpiętego okna (zapamiętywane w sesji/ustawieniach).</summary>
    public double? Left { get; internal set; }
    public double? Top { get; internal set; }
    public double? Width { get; internal set; }
    public double? Height { get; internal set; }
    public bool Maximized { get; internal set; }

    internal void RaiseLayoutState()
    {
        Raise(nameof(Detached)); Raise(nameof(IsAttached)); Raise(nameof(CanDetach)); Raise(nameof(CanClose)); Raise(nameof(DetachTip)); Raise(nameof(ShowActiveEdge));
        Raise(nameof(BackgroundText));
    }

    public ChartSpec ToSpec() => new()
    {
        Symbol = _inst.UiName, Interval = _interval.Label, Mode = _mode == SessionMode.Rth ? "RTH" : "ETH",
        Id = Id, Detached = false, Slot = -1,   // położenie: okna obszaru (ChartLayoutState.Windows)
        Footprint = _footprint.Clone(),
        Indicators = _indicators.HasState ? _indicators.Clone() : null,
        VaToolbar = _vaToolbar,
        Va = _va.Any ? _va.Clone() : null,
        DrawingsHidden = _drawingsHidden,
        Kind = _tpo is null ? null : ChartSpec.KindTpo,
        Tpo = _tpo?.Clone(),
        TpoLayout = _tpoLayout is { } l && (l.Any || l.Modified) ? l.Clone() : null,
    };

    // ───────────────────────── panel TPO Chart ─────────────────────────
    private VdReplay.Core.Tpo.TpoSettings? _tpo;
    private VdReplay.Core.Tpo.TpoLayout? _tpoLayout;

    /// <summary>Panel TPO Chart (zamiast wykresu świec: profile TPO ze świec interwału Build from).</summary>
    public bool IsTpo => _tpo is not null;
    public bool IsCandleChart => _tpo is null;
    /// <summary>Wykres świec wolumenowych/tickowych (V/T): bez narzędzi opartych na czasie (profile, footprint, TPO, statystyki…) — etap B.</summary>
    public bool IsTickChart => _interval.IsTickBased;
    public bool IsTimeChart => !_interval.IsTickBased;
    public string VaButtonTip => IsTickChart ? "Volume Analysis toolbar (on volume/tick charts everything except the tape)" : "Volume Analysis toolbar";
    /// <summary>Ile kontraktów/transakcji brakuje do zamknięcia bieżącej świecy V/T (null = wykres czasowy albo brak silnika).</summary>
    public long? TickRemaining => _engine?.TickCandles is { } t ? t.Remaining : null;
    public const string TickChartNote = "Volume and tick charts: footprint, profiles, VWAP, TPO, time statistics, delta and Big trades are not available yet.";
    /// <summary>Ustawienia panelu TPO (null dla zwykłego wykresu).</summary>
    public VdReplay.Core.Tpo.TpoSettings? Tpo => _tpo;
    public VdReplay.Core.Tpo.TpoLayout TpoLayout => _tpoLayout ??= new VdReplay.Core.Tpo.TpoLayout();
    /// <summary>Zmiana ustawień TPO: true = przelicz profile (VA %, IB, krok…), false = tylko przerysuj.</summary>
    public event Action<bool>? TpoChanged;

    /// <summary>Ustawienia wyglądu TPO zmienione (STYLE, okno zębatka) — przerysowanie i zapis.</summary>
    public void TpoStyleChanged() { if (_tpo is null) return; _tpo.Normalize(); Raise(nameof(TpoStatsShown)); Raise(nameof(TpoVolumeShown)); TpoChanged?.Invoke(false); ViewParamsChanged?.Invoke(); }

    /// <summary>Przycisk statystyk na pasku TPO podświetlony, gdy tabela jest widoczna.</summary>
    public bool TpoStatsShown => _tpo?.ShowStats == true;
    /// <summary>Przycisk VOLUME ANALYSIS na pasku TPO podświetlony, gdy profil wolumenu jest włączony.</summary>
    public bool TpoVolumeShown => _tpo?.VolumeProfile == true;

    /// <summary>Dane footprintu (wolumen, delta z agresora, transakcje) dla panelu TPO — niezależnie od przełącznika CLUSTER; null bez serwisu danych.</summary>
    public FootprintFeed? TpoFeed
    {
        get
        {
            if (_tpo is null || _svc is null) return null;
            if (_feed is null || _feedInst != _inst)
            {
                _feed?.Dispose();
                var store = _svc.Footprints(_inst);
                store.OnError ??= (day, ex) => CrashLog.Write("Footprint " + day, ex);
                _feed = new FootprintFeed(_inst, store); _feedInst = _inst;
            }
            return _feed;
        }
    }

    /// <summary>Ustawienia TPO wymagające przeliczenia profili (Value Area %, IB) — przeliczenie z korektą kroku i zapis.</summary>
    public void TpoRecalcChanged() { if (_tpo is null) return; _tpo.Normalize(); TpoChanged?.Invoke(true); ViewParamsChanged?.Invoke(); }

    /// <summary>Układ profili zmieniony (Merge / Divide / stany / POC ray) — zapis.</summary>
    public void TpoLayoutChanged() => ViewParamsChanged?.Invoke();

    /// <summary>„Apply” w okienku AGGREGATION: nowa agregacja (Build from = interwał świec panelu), zakres historii i krok; przeładowanie świec i przeliczenie.</summary>
    public void ApplyTpoAggregation(VdReplay.Core.Tpo.TpoSettings draft)
    {
        if (_tpo is null) return;
        _tpo.BuildValue = draft.BuildValue; _tpo.BuildPeriod = draft.BuildPeriod; _tpo.ProfileValue = draft.ProfileValue; _tpo.ProfilePeriod = draft.ProfilePeriod;
        _tpo.HistoryDays = draft.HistoryDays; _tpo.SplitSessions = draft.SplitSessions; _tpo.UseCustomStep = draft.UseCustomStep; _tpo.CustomStep = draft.CustomStep;
        _tpo.Normalize();
        var iv = _tpo.BuildInterval;
        if (iv != _interval) { _ = SetIntervalAsync(iv); }
        TpoChanged?.Invoke(true);
        ViewParamsChanged?.Invoke();
    }

    // ───────────────────────── dolny pasek Volume Analysis ─────────────────────────
    /// <summary>Pasek Volume Analysis jest pokazany (na wykresie V/T zawsze schowany; zapamiętany wybór wraca po powrocie na wykres czasowy).</summary>
    public bool VaToolbar => _vaToolbar;
    public void SetVaToolbar(bool on)
    {
        if (_vaToolbar == on) return;
        _vaToolbar = on; Raise(nameof(VaToolbar));
        ViewParamsChanged?.Invoke();
    }

    /// <summary>Narzędzia Volume Analysis poza Cluster (profile, VWAP…); po zmianie wołaj <see cref="VaChanged"/>.</summary>
    public VaSettings Va => _va;

    private string? _drawMode;
    /// <summary>Uzbrojone rysowanie obiektu z paska VA („profile” = Custom profile, „vwap” = Custom VWAP); null = brak. Nie jest zapisywane.</summary>
    public string? DrawMode => _drawMode;
    public void ArmDraw(string? mode)
    {
        if (_drawMode == mode) return;
        _drawMode = mode; Raise(nameof(DrawMode));
        if (mode is not null && _drawTool is not null) { _drawTool = null; Raise(nameof(DrawTool)); DrawToolChanged?.Invoke(); }
        FootprintStateChanged?.Invoke();
    }

    // ───────────────────────── narzędzia rysowania (lewy pasek wykresu) ─────────────────────────
    private string? _drawTool;
    private bool _drawingsHidden;
    private DrawingSet? _ownDrawings;
    private DrawingPrefs? _ownPrefs;

    /// <summary>Wybrane narzędzie rysowania (null = kursor). Nie jest zapisywane.</summary>
    public string? DrawTool => _drawTool;
    /// <summary>Zmiana narzędzia (lewy pasek podświetla wybrane, wykres zaczyna/kończy rysowanie).</summary>
    public event Action? DrawToolChanged;
    /// <summary>Rysunki tego symbolu zmieniły się na innym wykresie albo zmieniły się ustawienia narzędzi (ulubione, magnes…).</summary>
    public event Action? DrawingsRefresh;

    /// <summary>Wybór narzędzia z paska/menu. „Custom profile” uzbraja istniejące narzędzie paska VA (osobny model).</summary>
    public void ArmTool(string? id)
    {
        if (id == DrawingTools.CustomProfile) { if (_drawTool is not null) { _drawTool = null; Raise(nameof(DrawTool)); DrawToolChanged?.Invoke(); } ArmDraw("profile"); return; }
        if (id is not null && DrawingTools.Find(id) is not { Implemented: true }) return;
        if (_drawTool == id) return;
        _drawTool = id;
        if (id is not null && _drawMode is not null) ArmDraw(null);
        Raise(nameof(DrawTool)); DrawToolChanged?.Invoke();
    }

    /// <summary>Rysunki sesji (wszystkie symbole) — wspólne z układem wykresów; wykres bez układu (testy) ma własne.</summary>
    public DrawingSet DrawingSet => Owner?.Drawings ?? (_ownDrawings ??= new DrawingSet());
    /// <summary>Rysunki symbolu tego wykresu (ta sama lista na wszystkich wykresach tego symbolu).</summary>
    public List<DrawingObject> Drawings => DrawingSet.For(_inst.UiName);
    /// <summary>Ulubione, magnes, tryb ciągłego rysowania, „Set as default” — globalne (settings.json).</summary>
    public DrawingPrefs DrawingPrefs => Owner?.DrawingPrefs ?? (_ownPrefs ??= new DrawingPrefs());

    /// <summary>„Hide all drawings” tego wykresu (zapis w sesji).</summary>
    public bool DrawingsHidden => _drawingsHidden;
    public void SetDrawingsHidden(bool hidden)
    {
        if (!hidden) foreach (var d in Drawings) d.Hidden = false;   // „pokaż wszystkie” odkrywa też pojedynczo ukryte
        if (_drawingsHidden == hidden && hidden) return;
        _drawingsHidden = hidden; Raise(nameof(DrawingsHidden));
        DrawingsRefresh?.Invoke();
        DrawingsChanged();
    }

    /// <summary>Rysunki zmienione na tym wykresie: pozostałe wykresy tego symbolu przerysowują się, układ idzie do zapisu.</summary>
    public void DrawingsChanged()
    {
        Owner?.DrawingsTouched(this);
        ViewParamsChanged?.Invoke();
    }

    /// <summary>Usuwa wszystkie rysunki symbolu tego wykresu.</summary>
    public int RemoveAllDrawings()
    {
        var n = Drawings.Count;
        if (n == 0) return 0;
        Drawings.Clear();
        DrawingsRefresh?.Invoke();
        DrawingsChanged();
        return n;
    }

    /// <summary>Zmienione ustawienia narzędzi (ulubione, magnes, Stay in drawing mode, Set as default) — wszystkie wykresy odświeżają pasek, ustawienia idą do zapisu.</summary>
    public void DrawingPrefsChanged()
    {
        DrawingPrefs.Normalize();
        if (Owner is { } o) o.DrawingPrefsTouched(); else DrawingsRefresh?.Invoke();
    }

    internal void DrawingsChangedElsewhere() => DrawingsRefresh?.Invoke();

    /// <summary>Zmiana ustawień narzędzi VA — odśwież wykres i pasek, zapisz układ.</summary>
    public void VaChanged()
    {
        _va.Normalize();
        CapturePowerPresets();   // zmiana w oknie zapisuje się do aktywnych presetów Big trades (ETH i RTH)
        Raise(nameof(Va));
        FootprintStateChanged?.Invoke();
        Owner?.HistoryTouched(this);
        ViewParamsChanged?.Invoke();
    }

    // ───────────────────────── footprint (Cluster) ─────────────────────────
    /// <summary>Ustawienia footprintu tego wykresu (zmieniane przez okno ustawień; po zmianie wołaj <see cref="FootprintChanged"/>).</summary>
    public FootprintSettings Footprint => _footprint;
    public bool FootprintEnabled => _footprint.Enabled;
    /// <summary>Przełącznik CLUSTER, zmiana ustawień footprintu albo źródła danych — wykres musi się odświeżyć.</summary>
    public event Action? FootprintStateChanged;

    private bool _clusterView;
    /// <summary>Przybliżenie „Footprint view” jest włączone (liczby w komórkach); ustawia je wykres, przycisk i okienko tylko je pokazują.</summary>
    public bool ClusterViewActive { get => _clusterView; internal set { if (Set(ref _clusterView, value)) Raise(nameof(ClusterViewTip)); } }
    public string ClusterViewTip => _clusterView ? "Footprint view: click (or Z) to return to the previous view" : "Footprint view: zoom in so the footprint cells show numbers (Z). Click again to return.";
    /// <summary>Prośba o przełączenie widoku (przycisk, okienko CLUSTER, skrót Z) — obsługuje wykres.</summary>
    internal event Action? ClusterViewRequested;
    /// <summary>Przełącza „Footprint view”; działa tylko przy włączonym CLUSTER.</summary>
    public void ToggleClusterView() { if (FootprintEnabled) ClusterViewRequested?.Invoke(); }

    /// <summary>Prośba „do ostatniego baru” (przycisk, klawisz End) — obsługuje wykres.</summary>
    internal event Action? ScrollToLastRequested;
    public void ScrollToLast() => ScrollToLastRequested?.Invoke();

    public void ToggleFootprint() { _footprint.Enabled = !_footprint.Enabled; FootprintChanged(); }

    /// <summary>Ustawienia footprintu zostały zmienione — odśwież wykres i zapisz układ.</summary>
    public void FootprintChanged()
    {
        _footprint.Normalize();
        Raise(nameof(FootprintEnabled));
        FootprintStateChanged?.Invoke();
        Owner?.HistoryTouched(this);
        ViewParamsChanged?.Invoke();
    }

    /// <summary>Podmienia ustawienia footprintu (np. „Reset”, „Set as default”), zachowując stan włączenia.</summary>
    public void ReplaceFootprint(FootprintSettings s) { s.Enabled = _footprint.Enabled; _footprint = s; _hist?.BindFootprint(_footprint); FootprintChanged(); }

    // ───────────────────────── History globalne ─────────────────────────
    /// <summary>Podpina globalne ustawienia History (wspólne obiekty dla wszystkich wykresów) do narzędzi tego wykresu.</summary>
    internal void BindHistory(HistoryGlobals g) { _hist = g; g.Bind(_footprint, _va, _indicators); }

    // ───────────────────────── presety Big trades ─────────────────────────
    /// <summary>
    /// Aktywne presety Big trades tego wykresu, osobno dla części dnia: ETH (poza godzinami RTH instrumentu) i RTH. Oba działają naraz na tym samym wykresie;
    /// treść części ETH jest w <see cref="VaSettings.Power"/>, części RTH w <see cref="VaSettings.PowerRth"/>, zmiany ustawień wracają do presetu danej części. Null, gdy presety są wyłączone.
    /// </summary>
    public PowerPreset? PowerPreset { get; private set; }
    public PowerPreset? PowerPresetRth { get; private set; }
    public PowerPreset? PowerPresetOf(bool rth) => rth ? PowerPresetRth : PowerPreset;
    private string? _powerKey;
    private bool? _powerEditRth;

    /// <summary>Którą część dnia edytują instancje #1-#5 w okienku: wybrana ręcznie albo (domyślnie) ta, w której jest teraz ostatnia świeca wykresu/replayu.</summary>
    public bool PowerEditRth
    {
        get => _powerEditRth ?? (CandleCount > 0 && VaSessions.InRth(_inst, Candles[CandleCount - 1].Time));
        set => _powerEditRth = value;
    }

    /// <summary>Wczytuje presety pasujące do instrumentu (osobno dla ETH i RTH); bez <paramref name="force"/> tylko gdy zmienił się instrument (ręczny wybór trwa do jego zmiany). Tryb wykresu ETH/RTH nie ma wpływu.</summary>
    internal void AutoPickPowerPreset(bool force = false)
    {
        if (!PowerPresetStore.Enabled) return;
        var key = _inst.UiName;
        if (!force && key == _powerKey) return;
        _powerKey = key; _powerEditRth = null;
        var book = PowerPresetStore.Book;
        SelectPowerPreset(book.Pick(key, false), false, withTable: true);
        SelectPowerPreset(book.Pick(key, true), true, withTable: false);
    }

    /// <summary>Wybór presetu dla części dnia (ręczny albo automatyczny): jego ustawienia trafiają do narzędzi tego wykresu. Znacznik tabeli bierze się z presetu ETH i z każdego wybranego ręcznie.</summary>
    internal void SelectPowerPreset(PowerPreset p, bool rth, bool withTable = true)
    {
        if (rth) PowerPresetRth = p; else PowerPreset = p;
        p.ApplyTo(_va, rth, withTable);
        Raise(nameof(PowerPreset));
        FootprintStateChanged?.Invoke();
        ViewParamsChanged?.Invoke();
    }

    /// <summary>Zmiana w oknie ustawień wraca do aktywnych presetów (każda część do swojego); gdy obie części mają ten sam preset, druga część dostaje zmianę od razu.</summary>
    private void CapturePowerPresets()
    {
        if (PowerPreset is not { } pe) return;
        var pr = PowerPresetRth ?? pe;
        bool changed;
        if (ReferenceEquals(pe, pr))
        {
            if (pe.CaptureFrom(_va, false)) { changed = true; pe.ApplyTo(_va, true, false); }
            else if (_va.PowerRth is not null && pe.CaptureFrom(_va, true)) { changed = true; pe.ApplyTo(_va, false, false); }
            else changed = false;
        }
        else changed = pe.CaptureFrom(_va, false) | pr.CaptureFrom(_va, true);
        if (changed) { PowerPresetStore.Save(); Owner?.PowerPresetsTouched(this); }
    }

    /// <summary>Preset został zmieniony (treść, nazwa, lista) — zapis, a inne wykresy z tym samym presetem się odświeżają; ten wykres dobiera nowy, gdy jego preset zniknął.</summary>
    internal void PowerPresetsEdited()
    {
        PowerPresetStore.Save();
        ReloadPowerPreset();
        Owner?.PowerPresetsTouched(this);
    }

    /// <summary>Po zmianie presetów gdzie indziej: wczytuje aktywne presety od nowa albo, gdy któryś usunięto, dobiera pasujący dla tej części.</summary>
    internal void ReloadPowerPreset()
    {
        if (!PowerPresetStore.Enabled) return;
        var book = PowerPresetStore.Book;
        foreach (var rth in new[] { false, true })
        {
            if (PowerPresetOf(rth) is { } p && book.Presets.Contains(p)) p.ApplyTo(_va, rth, withTable: !rth);
            else SelectPowerPreset(book.Pick(_inst.UiName, rth), rth, withTable: !rth);
        }
        FootprintStateChanged?.Invoke();
    }

    /// <summary>Ustawienia History innego wykresu zmieniły się — odśwież ten wykres.</summary>
    internal void HistoryChangedElsewhere() => FootprintStateChanged?.Invoke();

    // ───────────────────────── ustawienia wykresu (separatory czasu, poziomy ceny) ─────────────────────────
    private ChartOptions _options = new();
    /// <summary>Globalne ustawienia wykresu (wspólny obiekt wszystkich wykresów, zapis w settings.json).</summary>
    public ChartOptions Options => _options;
    internal void BindOptions(ChartOptions o) => _options = o;
    /// <summary>Zmieniły się ustawienia wykresu (to okno albo inny wykres) — wykres przerysowuje rysunek.</summary>
    public event Action? OptionsChanged;
    /// <summary>Okno „Chart settings” zmieniło ustawienia: odśwież wszystkie wykresy i zapisz.</summary>
    public void ChartOptionsChanged()
    {
        _options.Normalize();
        OptionsChanged?.Invoke();
        Owner?.OptionsTouched(this);
    }
    internal void OptionsChangedElsewhere() => OptionsChanged?.Invoke();

    /// <summary>Zapisuje bieżące ustawienia jako domyślne dla nowych wykresów.</summary>
    public void SaveFootprintAsDefault()
    {
        if (_appSettings is null) return;
        var d = _footprint.Clone(); d.Enabled = false;
        _appSettings.FootprintDefaults = d;
        SettingsDirty?.Invoke();
    }

    // ───────────────────────── Delta i Cumulative delta (podokna) ─────────────────────────
    public IndicatorSettings Indicators => _indicators;
    /// <summary>Okienko Indicators: dodaj wskaźnik z rejestru (już dodany zostaje, nie dubluje się).</summary>
    public void AddIndicator(string id) { if (_indicators.IsAdded(id)) return; if (_indicators.Add(id)) { Views.IndicatorDefaults.ApplyTo(_indicators, id); IndicatorsChanged(); } }
    /// <summary>Kosz w legendzie.</summary>
    public void RemoveIndicator(string id) { if (!_indicators.IsAdded(id)) return; _indicators.Remove(id); IndicatorsChanged(); }
    /// <summary>Oko w legendzie: ukryty wskaźnik nie rysuje się, wiersz legendy zostaje.</summary>
    public void SetIndicatorHidden(string id, bool hidden) { if (_indicators.IsHidden(id) == hidden) return; _indicators.SetHidden(id, hidden); IndicatorsChanged(); }
    /// <summary>Przycisk ^ / v pod legendą: zwinięcie nazw wskaźników zmienia tylko warstwę legendy (rysunek wykresu zostaje), więc tu sam zapis.</summary>
    public void SetLegendCollapsed(bool collapsed) { if (_indicators.LegendCollapsed == collapsed) return; _indicators.LegendCollapsed = collapsed; ViewParamsChanged?.Invoke(); }
    /// <summary>History podokien Delta i Cumulative delta (jak daleko wstecz słupki są liczone i rysowane).</summary>
    public void SetPaneHistory(HistorySpan h)
    {
        if (_hist is not null) { _hist.Delta.All = h.All; _hist.Delta.Value = h.Value; _hist.Delta.Unit = h.Unit; _indicators.History = _hist.Delta; }
        else _indicators.History = h.Clone();
        IndicatorsChanged();
    }

    /// <summary>Zmiana podokien (włączenie, wysokość, reset CVD) — odśwież wykres i zapisz układ.</summary>
    public void IndicatorsChanged()
    {
        _indicators.Normalize();
        FootprintStateChanged?.Invoke();
        Owner?.HistoryTouched(this);
        ViewParamsChanged?.Invoke();
    }

    private long _firstTick = -1; private Instrument? _firstTickInst;
    /// <summary>Pierwsza minuta zbudowana z ticków (wcześniejsze minuty nie mają delty).</summary>
    public long FirstTickSec
    {
        get
        {
            if (_firstTickInst != _inst) { _firstTick = _svc?.FirstTickMinute(_inst) ?? 0; _firstTickInst = _inst; }
            return _firstTick;
        }
    }

    /// <summary>Dane footprintu bieżącego symbolu (null, gdy CLUSTER wyłączony albo brak serwisu danych).</summary>
    public FootprintFeed? Feed
    {
        get
        {
            if ((!_footprint.Enabled && !_va.NeedsLevels && !_indicators.NeedsLevels) || _svc is null) return null;
            if (_feed is null || _feedInst != _inst)
            {
                _feed?.Dispose();
                var store = _svc.Footprints(_inst);
                store.OnError ??= (day, ex) => CrashLog.Write("Footprint " + day, ex);
                _feed = new FootprintFeed(_inst, store); _feedInst = _inst;
            }
            return _feed;
        }
    }

    private TapeReader? _tape; private Instrument? _tapeInst;
    /// <summary>Taśma transakcji (T&amp;S) bieżącego symbolu; null bez serwisu danych.</summary>
    public TapeReader? Tape
    {
        get
        {
            if (_svc is null) return null;
            if (_tape is null || _tapeInst != _inst) { _tape = new TapeReader(_svc.Footprints(_inst)); _tapeInst = _inst; }
            return _tape;
        }
    }

    public ObservableCollection<ChipItem> Intervals { get; } = [];
    public ObservableCollection<ChipItem> Sessions { get; } = [];
    public ICommand SetIntervalCommand { get; }
    public ICommand SetSessionCommand { get; }

    public Instrument Instrument => _inst;
    public ChartInterval Interval => _interval;
    public SessionMode Mode => _mode;
    /// <summary>Świece do pokazania: w replayu — bufor silnika (ważne [0, CandleCount)), poza nim — pełna historia.</summary>
    public Candle[] Candles => _engine?.Items ?? _vtPreview?.Items ?? _candles;
    public int CandleCount => _engine?.Count ?? _vtPreview?.Count ?? _candles.Length;
    public ReplayEngine? Engine => _engine;
    public M1Bar[] M1 => _m1;
    public bool IsRebuilding => _rebuilding;
    public string Title => _tpo is null ? $"{_inst.UiName} · {_interval.Label}" : $"{_inst.UiName} · TPO";

    /// <summary>Komunikat na środku wykresu (ładowanie / budowa cache); pusty = brak nakładki.</summary>
    public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(ShowStatus)); } }
    public bool ShowStatus => _status.Length > 0;
    private bool _noData;
    /// <summary>Symbol nie ma żadnych danych — nakładka pokazuje przycisk „Get data…” (pusty &lt;data&gt; u nowego usera).</summary>
    public bool NoData { get => _noData; private set => Set(ref _noData, value); }

    /// <summary>Po dodaniu danych (Get data, MCP): wykres bez danych tego instrumentu wczytuje się od nowa.</summary>
    internal void ReloadIfEmpty(string uiName)
    {
        if (!string.Equals(_inst.UiName, uiName, StringComparison.OrdinalIgnoreCase)) return;
        if (_m1.Length > 0 && !_noData) return;
        _inst = Instrument.ByUiName(uiName);
        _ = LoadAsync();
    }
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public bool HasProgress { get => _hasProgress; private set => Set(ref _hasProgress, value); }
    /// <summary>Informacja w nagłówku o budowie cache innych symboli w tle (pokazywana tylko na pierwszym wykresie głównego okna).</summary>
    public string BackgroundText => Owner?.BackgroundFor(this) ?? "";

    /// <summary>Świece się zmieniły (true = zresetuj widok do domyślnego).</summary>
    public event Action<bool>? CandlesChanged;
    /// <summary>Zmienił się interwał lub ETH/RTH (sesja replaya zapisuje je u siebie).</summary>
    public event Action? ViewParamsChanged;
    /// <summary>Zmieniło się coś zapisywanego w ustawieniach (np. lista własnych interwałów).</summary>
    public event Action? SettingsDirty;

    private void SyncChips()
    {
        foreach (var c in Intervals) c.IsSelected = (ChartInterval)c.Value == _interval;
        foreach (var c in Sessions) c.IsSelected = (SessionMode)c.Value == _mode;
        Raise(nameof(Title)); Raise(nameof(VaToolbar)); Raise(nameof(IsTickChart)); Raise(nameof(IsTimeChart)); Raise(nameof(VaButtonTip));
    }

    public async Task SetSymbolAsync(string uiName)
    {
        var inst = Instrument.ByUiName(uiName);
        if (inst == _inst && _m1.Length > 0) return;
        _inst = inst;
        AutoPickPowerPreset();
        SyncChips();
        ViewParamsChanged?.Invoke();
        await LoadAsync();
    }

    public async Task SetIntervalAsync(ChartInterval i)
    {
        if (i == _interval) return;
        _interval = i;
        SyncChips();
        ViewParamsChanged?.Invoke();
        await ReaggregateAsync();
    }

    public async Task SetSessionAsync(SessionMode m)
    {
        if (m == _mode) return;
        _mode = m;
        AutoPickPowerPreset();
        SyncChips();
        ViewParamsChanged?.Invoke();
        await ReaggregateAsync();
    }

    /// <summary>
    /// Dodaje własny interwał (np. "90m", "2h", "2D") jako chip i od razu go włącza. Zwraca komunikat błędu albo null.
    /// Interwał równy presetowi lub już dodanemu po prostu się zaznacza.
    /// </summary>
    public string? AddCustomInterval(string? text)
    {
        if (!ChartInterval.TryParse(text, out var iv, out var err)) return err;
        if (Intervals.All(c => (ChartInterval)c.Value != iv))
        {
            Intervals.Add(new ChipItem(iv.Label, iv, isCustom: true));
            Owner?.CustomIntervalAdded(iv, this);
            SettingsDirty?.Invoke();
        }
        _ = SetIntervalAsync(iv);
        return null;
    }

    /// <summary>Usuwa własny interwał; jeśli był aktywny, wykres wraca do 5m.</summary>
    public void RemoveCustomInterval(ChartInterval iv)
    {
        var chip = Intervals.FirstOrDefault(c => c.IsCustom && (ChartInterval)c.Value == iv);
        if (chip is null) return;
        Intervals.Remove(chip);
        Owner?.CustomIntervalRemoved(iv, this);
        SettingsDirty?.Invoke();
        if (iv == _interval) _ = SetIntervalAsync(ChartInterval.M5);
    }

    /// <summary>Ustawia interwał i ETH/RTH bez przeliczania (przed otwarciem sesji replaya, które buduje świece samo).</summary>
    internal void SetViewParamsQuiet(ChartInterval iv, SessionMode mode)
    {
        _interval = iv; _mode = mode;
        AutoPickPowerPreset();
        if (Intervals.All(c => (ChartInterval)c.Value != iv)) Intervals.Add(new ChipItem(iv.Label, iv, isCustom: !iv.IsPreset));
        SyncChips();
    }

    /// <summary>Start: ładuje bieżący symbol, potem w tle dobudowuje cache pozostałych.</summary>
    public Task StartAsync() => LoadAsync();

    /// <summary>Dodaje chip własnego interwału dodanego na innym wykresie (nie zmienia interwału tego wykresu).</summary>
    internal void EnsureChip(ChartInterval iv)
    {
        if (Intervals.All(c => (ChartInterval)c.Value != iv)) Intervals.Add(new ChipItem(iv.Label, iv, isCustom: !iv.IsPreset));
        SyncChips();
    }

    /// <summary>Usuwa chip własnego interwału usuniętego na innym wykresie; gdy ten wykres go używał, wraca do 5m.</summary>
    internal void DropChip(ChartInterval iv)
    {
        var chip = Intervals.FirstOrDefault(c => c.IsCustom && (ChartInterval)c.Value == iv);
        if (chip is null) return;
        Intervals.Remove(chip);
        if (iv == _interval) _ = SetIntervalAsync(ChartInterval.M5);
    }

    /// <summary>Wczytuje M1 symbolu (wspólna tablica symbolu) z komunikatem o postępie budowy cache na tym wykresie. null = brak danych/błąd (komunikat zostaje).</summary>
    internal async Task<M1Bar[]?> FetchM1Async(Instrument inst)
    {
        if (_svc is null) return null;
        NoData = false;
        StatusText = $"Loading {inst.UiName}…";
        HasProgress = false;
        var progress = new Progress<BuildProgress>(p =>
        {
            if (p.Total <= 0) return;
            StatusText = p.Phase == "saving" ? $"Saving {inst.DataName} cache…" : $"Building {inst.DataName} cache… {p.Done}/{p.Total} days";
            Progress = (double)p.Done / p.Total;
            HasProgress = true;
        });
        try
        {
            var m1 = await Task.Run(() => _svc.LoadM1Shared(inst, progress));
            if (m1.Length == 0)
            {
                StatusText = NoDataText(inst);
                HasProgress = false; NoData = true;
                CrashLog.Info($"no data for {inst.UiName} (folder: {inst.TickDir(_svc.ArchiveRoot)})");
                return null;
            }
            return m1;
        }
        catch (Exception ex)
        {
            CrashLog.Write("LoadM1 " + inst.DataName, ex);
            StatusText = $"Could not load {inst.UiName}: {ex.Message}"; HasProgress = false;
            return null;
        }
    }

    /// <summary>Ustawia symbol/interwał/sesję i dane M1 przed podłączeniem silnika replaya (świece zbuduje silnik; pełna historia nie jest agregowana).</summary>
    internal void PrepareForReplay(Instrument inst, ChartInterval iv, SessionMode mode, M1Bar[] m1)
    {
        _engine = null;
        _inst = inst; _m1 = m1; _loadedInst = inst; _candles = [];
        SetViewParamsQuiet(iv, mode);
    }

    private Instrument? _loadedInst;

    private async Task LoadAsync(bool aggregate = true)
    {
        if (_svc is null) return;
        var gen = ++_loadGen;
        var inst = _inst;
        _m1 = [];
        _loadedInst = null;
        SetCandles([], false);
        var m1 = await FetchM1Async(inst);
        if (gen != _loadGen || m1 is null) return;
        _m1 = m1;
        _loadedInst = inst;
        if (aggregate)
        {
            var tAgg = System.Diagnostics.Stopwatch.StartNew();
            await ReaggregateAsync();
            if (!_startLogged)
            {
                _startLogged = true;
                CrashLog.Info($"first candles {inst.UiName}: {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:F0} ms since process start (aggregation {tAgg.ElapsedMilliseconds} ms, {_m1.Length} M1 bars)");
            }
        }
        else { StatusText = ""; HasProgress = false; }
        if (gen == _loadGen) Owner?.ChartLoaded();
    }

    private async Task ReaggregateAsync()
    {
        var g = ++_aggGen;
        var m1 = _m1; var iv = _interval; var mode = _mode; var inst = _inst;
        if (_engine is { } eng)
        {
            // replay: silnik przebudowuje świece z M1 zamkniętych do kursora (kursor się nie rusza, odtwarzanie czeka)
            _rebuilding = true; Raise(nameof(IsRebuilding));
            try { await Task.Run(() => eng.Rebuild(iv, mode)); }
            finally { _rebuilding = false; Raise(nameof(IsRebuilding)); }
            if (g != _aggGen || _engine != eng) return;
            Raise(nameof(Candles));
            CandlesChanged?.Invoke(true);
            return;
        }
        if (iv.IsTickBased) { await ShowTickPreviewAsync(g, m1, iv, mode, inst); return; }
        _vtPreview = null;
        if (m1.Length == 0) { SetCandles([], true); return; }
        StatusText = "";
        HasProgress = false;
        var c = await Task.Run(() => Aggregator.Aggregate(m1, iv, mode, inst));
        if (g != _aggGen) return;
        SetCandles(c, true);
    }

    /// <summary>
    /// Świece V/T poza sesją replaya: z ticków archiwum, jak świece czasowe z M1 — ostatni dzień ticków do końca, starsze dni dochodzą przy przewijaniu w lewo
    /// (te same dni z pamięci podręcznej co w replayu). Bez ticków instrumentu wykres pokazuje komunikat.
    /// </summary>
    private async Task ShowTickPreviewAsync(long g, M1Bar[] m1, ChartInterval iv, SessionMode mode, Instrument inst)
    {
        _vtPreview = null;
        var store = _svc?.TickStore(inst);
        if (_svc is null || store is null || store.Days.Count == 0 || m1.Length == 0)
        {
            SetCandles([], true);
            StatusText = $"No tick data for {inst.UiName}. Volume and tick candles are built from ticks."; HasProgress = false;
            return;
        }
        StatusText = "Building candles from ticks…"; HasProgress = false;
        var vgen = ++_vtPrevGen;
        ReplayEngine? eng = null;
        try
        {
            var cache = _svc.VtCache; var firstTick = _svc.FirstTickMinute(inst);
            eng = await Task.Run(() =>
            {
                var e = new ReplayEngine(inst, m1, store, firstTick, iv, mode, cache);
                var target = Math.Min(ReplayEngine.UtcDayLastUs(store.Days[^1]), e.EndLimitUs);
                for (var i = 0; i < 1000; i++)
                {
                    var r = e.Seek(target);
                    if (r.Status != AdvanceStatus.Waiting) break;
                    store.Load(r.Day!);
                }
                return e;
            });
        }
        catch (Exception ex) { CrashLog.Write("V/T preview", ex); SetCandles([], true); StatusText = "Could not read ticks: " + ex.Message; return; }
        if (g != _aggGen || vgen != _vtPrevGen || _engine is not null) return;
        _vtPreview = eng; _candles = [];
        StatusText = ""; HasProgress = false;
        Raise(nameof(Candles));
        CandlesChanged?.Invoke(true);
    }

    /// <summary>Źródło świec V/T do doczytywania historii: silnik replaya albo silnik podglądu.</summary>
    private ReplayEngine? VtSource => _engine ?? _vtPreview;
    /// <summary>Builder świec V/T tego wykresu (order flow świec: footprint, delta, CVD); null na wykresie czasowym.</summary>
    public TickCandleBuilder? TickBuilder => IsTickChart ? VtSource?.TickCandles : null;
    /// <summary>Ile świec V/T dołożono na początek przy doczytywaniu (wykres przesuwa o różnicę widok, żeby świece nie „skakały”).</summary>
    public long VtPrepended => VtSource?.VtPrepended ?? 0;
    /// <summary>Można doczytać starsze świece V/T (jest co doczytać i nic innego nie rusza silnika).</summary>
    public bool CanLoadOlder => IsTickChart && !_olderBusy && !_rebuilding && VtSource is { VtMayHaveOlder: true } && Owner?.EngineBusy?.Invoke() != true;
    /// <summary>Koniec doczytywania (z dniem lub bez) — wykres może zapytać ponownie.</summary>
    public event Action? OlderFinished;

    /// <summary>
    /// Doczytuje starszy dzień świec V/T (z pamięci podręcznej lub z ticków, poza wątkiem UI) i dokłada go na początek wykresu.
    /// Dzień bez świec (weekend) jest pomijany — doczytuje do pierwszego dnia ze świecami albo do początku archiwum.
    /// </summary>
    internal async void RequestOlder()
    {
        if (!CanLoadOlder || VtSource is not { } eng) return;
        _olderBusy = true;
        try
        {
            for (var guard = 0; guard < 20; guard++)
            {
                if (eng.BeginOlder() is not { } req) break;
                var day = await Task.Run(() => eng.BuildOlder(req));
                if (VtSource != eng || Owner?.EngineBusy?.Invoke() == true || _rebuilding) break;   // w międzyczasie ruszono silnik: wynik wygasa, wykres zapyta ponownie
                var n = eng.ApplyOlder(req, day);
                if (n < 0) break;
                if (n > 0) { Raise(nameof(Candles)); CandlesChanged?.Invoke(false); break; }
            }
        }
        catch (Exception ex) { CrashLog.Write("Older V/T candles", ex); }
        finally { _olderBusy = false; OlderFinished?.Invoke(); }
    }

    /// <summary>Podłącza silnik replaya: wykres pokazuje świece silnika (do kursora), pełna historia jest zwalniana.</summary>
    internal void AttachEngine(ReplayEngine engine)
    {
        _engine = engine; _vtPreview = null;
        _candles = [];
        StatusText = ""; HasProgress = false;
        Raise(nameof(Candles)); Raise(nameof(Title));
        CandlesChanged?.Invoke(true);
    }

    /// <summary>Odłącza silnik bez przeliczania (wykres usuwany z sesji).</summary>
    internal void ReleaseEngine() { _engine = null; }

    /// <summary>Wraca do wykresu z pełną historią (koniec sesji replaya).</summary>
    internal Task DetachEngineAsync(bool reaggregate = true)
    {
        _engine = null;
        Raise(nameof(Candles));
        return reaggregate ? ReaggregateAsync() : Task.CompletedTask;
    }

    /// <summary>Kolejna klatka replaya: silnik zmienił świece (bufor, liczba); widok nie jest resetowany.</summary>
    internal void NotifyFrame() => CandlesChanged?.Invoke(false);

    internal void SetStatus(string text) { StatusText = text; HasProgress = false; }

    /// <summary>Zrzuty: uruchamia (asynchroniczne) składanie świec dla bieżącego interwału, np. V/T z ticków.</summary>
    internal void ReaggregateForSnapshot() => _ = ReaggregateAsync();

    /// <summary>Synchroniczne wczytanie (tryb zrzutów): bez wątków i bez dobudowy w tle.</summary>
    public void LoadSync(int? maxDays = null, bool aggregate = true)
    {
        if (_svc is null) return;
        // na puli wątków: Parquet.Net jest asynchroniczny, a blokowanie wątku UI na jego Task-ach kończy się zakleszczeniem
        var inst = _inst;
        _m1 = Task.Run(() => _svc.LoadM1Shared(inst, null, default, maxDays)).GetAwaiter().GetResult();
        _loadedInst = inst;
        if (aggregate) SetCandles(Aggregator.Aggregate(_m1, _interval, _mode, _inst), true);
        StatusText = "";
        if (_m1.Length == 0) { StatusText = NoDataText(inst); NoData = true; }
    }

    private static string NoDataText(Instrument inst) => $"No data for {inst.UiName} yet." + Environment.NewLine + "Download free data (Dukascopy) or import your own file.";

    private void SetCandles(Candle[] c, bool reset)
    {
        _candles = c;
        Raise(nameof(Candles));
        CandlesChanged?.Invoke(reset);
    }

    /// <summary>Tylko do zrzutów: pokazuje nakładkę budowy cache z zadanym postępem.</summary>
    internal void ShowBuildingForSnapshot(string text, double progress)
    {
        StatusText = text; Progress = progress; HasProgress = true;
    }

    /// <summary>Zapis widoku do starych pól ustawień (symbol/interwał/sesja) — odczyt starszych wersji aplikacji.</summary>
    public void ApplyLegacyTo(AppSettings s)
    {
        s.ChartSymbol = _inst.UiName;
        s.ChartInterval = _interval.Label;
        s.ChartSession = _mode == SessionMode.Rth ? "RTH" : "ETH";
    }

    /// <summary>Tylko w sesji: zamienia silnik na inny (zmiana symbolu wykresu w trakcie replaya).</summary>
    internal void SwapEngine(Instrument inst, M1Bar[] m1, ReplayEngine engine)
    {
        _inst = inst; _m1 = m1; _loadedInst = inst; _engine = engine;
        AutoPickPowerPreset();
        SyncChips();
        Raise(nameof(Candles));
        CandlesChanged?.Invoke(true);
        ViewParamsChanged?.Invoke();
    }
}
