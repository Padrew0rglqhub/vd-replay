using System.IO;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.App;

/// <summary>
/// Symulator zleceń sesji replaya (SIM — zero sieci, zero brokerów; zlecenia istnieją tylko w pamięci i w pliku sesji).
/// Jeden na obszar roboczy: Trade panel, DOM, wykresy i pasek historii czytają stąd i tu składają akcje. Broker karmi <see cref="SimFeed"/>
/// po każdym ruchu kursora replaya (także w tył — cofnięcie konta). Zapis: &lt;sesja&gt;/sim.json + trades.json.
/// </summary>
public sealed class TradingHub : ObservableBase
{
    private readonly ChartWorkspace _ws;
    private readonly AppSettings? _settings;
    private readonly Dictionary<string, string> _contract;
    private SimFeed? _feed;
    private Func<string, SimSource?>? _source;
    private string? _dir, _id = "", _name = "";
    private bool _dirty;
    private string _message = "";
    private bool _messageError;
    private readonly HashSet<string> _seenFills = [];
    private int _seenVersion = int.MinValue;
    private int _seenPropEvents;

    public TradingHub(ChartWorkspace ws, AppSettings? settings)
    {
        _ws = ws; _settings = settings;
        Settings = settings is null ? new TradeSettings() : settings.Trading ??= new TradeSettings();
        _contract = settings is null ? new(StringComparer.OrdinalIgnoreCase) : new(settings.TradeContracts ??= [], StringComparer.OrdinalIgnoreCase);
        Proposal.Changed += () => Updated?.Invoke();
        Shots.Context = () => Broker is { } b && _dir is { } d ? (d, Notebook, b) : null;
        Shots.Added += () => { _dirty = true; Save(); Updated?.Invoke(); };
        Shots.Written += () => { if (Broker is null) return; if (_dir is not null) Notebook.Sweep(_dir); Notebook.Touch(); Updated?.Invoke(); };   // sweep: plik dopisany po cofnięciu
        ToggleShotsCommand = new RelayCommand(() => ShotsOn = !ShotsOn);
    }

    /// <summary>Zrzuty i notatki bieżącej sesji (sim.json, eksport trades.json /2).</summary>
    public TradeNotebook Notebook { get; private set; } = new();
    /// <summary>Katalog sesji (null = brak sesji / zrzuty offscreen bez zapisu).</summary>
    public string? SessionDir => _dir;
    internal TradeShots Shots { get; } = new();

    /// <summary>zębatka „Trade screenshots”: automatyczne zrzuty przy wejściu i wyjściu (globalne, domyślnie wł.).</summary>
    public bool ShotsOn
    {
        get => _settings?.TradeShots ?? _shotsOn;
        set
        {
            if (ShotsOn == value) return;
            if (_settings is not null) _settings.TradeShots = value; else _shotsOn = value;
            Raise(nameof(ShotsOn)); Raise(nameof(ShotsText));
            SettingsDirty?.Invoke();
        }
    }
    private bool _shotsOn = true;
    public string ShotsText => ShotsOn ? "On" : "Off";
    public System.Windows.Input.ICommand ToggleShotsCommand { get; }

    public TradeSettings Settings { get; }
    public SimAccount Account { get; private set; } = new();
    /// <summary>Obszar roboczy (wykres sięga po stan paneli, np. znaczniki News).</summary>
    internal ChartWorkspace Workspace => _ws;
    public SimBroker? Broker { get; private set; }
    public TradeDesk? Desk { get; private set; }
    public TradeProposal Proposal { get; } = new();
    public bool HasSession => Broker is not null;
    /// <summary>Ostatni komunikat akcji (sukces albo powód odmowy).</summary>
    public string Message { get => _message; private set => Set(ref _message, value); }
    public bool MessageIsError { get => _messageError; private set => Set(ref _messageError, value); }
    /// <summary>Po każdej synchronizacji z kursorem, akcji i zmianie propozycji (słuchacze sprawdzają, co się zmieniło).</summary>
    public event Action? Updated;
    /// <summary>Klik w wiersz historii: pokaż na aktywnym wykresie (czas wejścia i wyjścia, µs) — bez cofania replaya.</summary>
    public event Action<string, long, long>? ShowTradeRequested;
    /// <summary>Ustawienia zmienione (do zapisu).</summary>
    public event Action? SettingsDirty;

    /// <summary>Ceny underlyingu (ticki + M1) — DOM liczy z nich wolumen na cenie.</summary>
    public SimSource? SourceOf(string underlying) => _source?.Invoke(underlying);
    /// <summary>Kursor replaya (µs), 0 poza sesją.</summary>
    public long TimeUs => _ws.TimeUs;

    public string ActiveUnderlying => _ws.Active.Instrument.UiName;
    public string ActiveContract => ContractFor(ActiveUnderlying);
    public string ContractFor(string underlying) =>
        (_contract.TryGetValue(underlying, out var c) || _contract.TryGetValue(LegacyKey(underlying), out c)) && string.Equals(Contracts.Get(c).Underlying, underlying, StringComparison.OrdinalIgnoreCase) ? c : Contracts.DefaultFor(underlying);

    /// <summary>Klucz sprzed zmiany nazwy NQ → MNQ w ustawieniach (wybór pełnego NQ nie ginie).</summary>
    private static string LegacyKey(string underlying) =>
        string.Equals(underlying, Instrument.Nq.UiName, StringComparison.OrdinalIgnoreCase) ? Instrument.LegacyNqName : underlying;

    public void SetContract(string underlying, string contract)
    {
        _contract[underlying] = contract;
        if (_settings is not null) _settings.TradeContracts = new(_contract);
        if (Proposal.Spec is { } s && s.Underlying == underlying) Proposal.Clear();
        SettingsDirty?.Invoke(); Updated?.Invoke();
    }

    public void TouchSettings() { SettingsDirty?.Invoke(); Updated?.Invoke(); }

    /// <summary>Ostatnia cena underlyingu (null = brak sesji / ceny).</summary>
    public double? Mark(string underlying) => Broker is { } b && b.TryGetMark(underlying, out var p, out _) ? p : null;

    // ───────────────────────── sesja ─────────────────────────
    /// <summary>Otwarcie sesji: konto i stan z sim.json (albo nowe), ceny z chwili <paramref name="cursorUs"/>.</summary>
    public void Open(string? dir, SessionInfo info, long cursorUs, Func<string, SimSource?> source, IReadOnlyList<string> underlyings)
    {
        Close();
        _dir = dir; _id = info.Id; _name = info.Name;
        var file = dir is null ? null : SimStore.Load(dir);
        Account = file?.Account ?? new SimAccount();
        var b = new SimBroker(Account.Spec, Account.StartBalance) { SlippageTicks = Math.Max(0, Account.SlippageTicks) };
        if (file is not null) b.Load(file.Broker);
        b.Changed += () => _dirty = true;
        Broker = b;
        Notebook = file?.Notebook ?? new TradeNotebook();
        _seenFills.Clear(); _seenFills.UnionWith(b.Fills.Select(f => f.Id)); _seenVersion = b.Version;
        _seenPropEvents = b.Prop?.Events.Count ?? 0;
        if (dir is not null) Notebook.Prune(b, dir);
        Desk = new TradeDesk(b, Settings);
        _feed = new SimFeed(b, source);
        _source = source;
        _feed.Reset(cursorUs, underlyings);
        _dirty = false;
        Message = ""; MessageIsError = false;
        Raise(nameof(HasSession));
        Updated?.Invoke();
    }

    public void Close()
    {
        if (Broker is null) return;
        Closing?.Invoke();   // szczegóły trade'u oddają niezapisaną notatkę
        Save(force: true);
        Broker = null; Desk = null; _feed = null; _dir = null; _source = null;
        Notebook = new TradeNotebook(); _seenFills.Clear();
        Proposal.Clear();
        Raise(nameof(HasSession));
        Updated?.Invoke();
    }

    /// <summary>Kursor replaya się ruszył (do przodu: fill i P/L po tickach; do tyłu: konto z chwili T).</summary>
    public void Sync(long us, IReadOnlyList<string> underlyings)
    {
        if (_feed is null || Broker is null) return;
        _feed.SyncTo(us, underlyings);
        CheckFills();
        if (Proposal is { Active: true, Anchored: true, Spec: { } s } && Mark(s.Underlying) is { } p) Proposal.Follow(p);
        Updated?.Invoke();
    }

    public void Save(bool force = false)
    {
        if (Broker is null || _dir is null || (!_dirty && !force)) return;
        try { SimStore.Save(_dir, Account, Broker, _id ?? "", _name ?? "", Notebook); _dirty = false; }
        catch (Exception ex) { CrashLog.Write("Save sim", ex); }
    }

    /// <summary>Saldo startowe (tylko na pustym koncie) i prowizja za kontrakt i stronę.</summary>
    public bool SetAccount(double startBalance, double commission)
    {
        if (Broker is null) return false;
        Account.Commission = Math.Max(0, commission);
        if (Math.Abs(startBalance - Broker.StartBalance) > 1e-9)
        {
            if (Broker.History.Count > 0 || Broker.Trades.Count > 0 || Broker.Orders.Count > 0) { Report(new(false, "Start balance can change only before the first trade")); return false; }
            Account.StartBalance = startBalance;
            var t = _ws.TimeUs;
            Broker.Reset(startBalance);
            _feed?.Reset(t, _ws.Charts.Select(c => c.Instrument.UiName).Distinct().ToList());
        }
        _dirty = true; Save();
        Report(new(true, "Account updated"));
        return true;
    }

    // ───────────────────────── akcje ─────────────────────────
    /// <summary>Akcja panelu na brokerze: zegar = kursor replaya, komunikat, zapis, odświeżenie.</summary>
    public DeskResult Run(Func<TradeDesk, DeskResult> action)
    {
        if (Desk is null || Broker is null) return Report(new(false, "Open a replay session first"));
        Broker.SetClock(Math.Max(Broker.Clock, _ws.TimeUs));
        DeskResult r;
        try { r = action(Desk); }
        catch (BrokerException ex) { r = new(false, ex.Message); }
        CheckFills();
        Save();
        return Report(r);
    }

    /// <summary>Zlecenie z DOM / Trade panelu / menu wykresu: przy włączonym „Confirm orders” (ustawienia → Trading (SIM)) najpierw okienko z opisem.</summary>
    public void Order(string what, Func<TradeDesk, DeskResult> action)
    {
        if (Desk is not null && ConfirmOrders && _ws.Confirm is { } ask) { ask("Confirm order", what + " (simulated account)?", "Send", () => Run(action)); return; }
        Run(action);
    }

    /// <summary>Ustawienia → Trading (SIM) → Confirm orders.</summary>
    public bool ConfirmOrders => _settings?.ConfirmOrders == true;

    /// <summary>Opis zlecenia w okienku potwierdzenia: „Buy 2 MNQ at ask”.</summary>
    public static string Describe(int side, int qty, string contract, string how) => $"{(side > 0 ? "Buy" : "Sell")} {qty} {contract} {how}";

    private DeskResult Report(DeskResult r)
    {
        Message = r.Message; MessageIsError = !r.Ok;
        Updated?.Invoke();
        return r;
    }

    /// <summary>LONG / SHORT: propozycja na aktywnym wykresie od bieżącej ceny.</summary>
    public void StartProposal(int side)
    {
        if (Proposal.Active && Proposal.Side == side) { Proposal.Clear(); Message = ""; MessageIsError = false; return; }   // ponowne kliknięcie tego samego = anuluj
        if (Mark(ActiveUnderlying) is not { } p) { Report(new(false, HasSession ? "No price yet - start the replay" : "Open a replay session first")); return; }
        Proposal.Start(Contracts.Get(ActiveContract), side, p);
        Message = "Drag entry, SL and TP on the chart, then TRADE"; MessageIsError = false;
    }

    /// <summary>Przeciągnięcie poziomu na wykresie / drabince: propozycja (p:…) albo zlecenia i ochrona (o:/sl:/tp:…).</summary>
    public void MoveLevel(IReadOnlyList<string> ids, double price)
    {
        if (ids.Count == 0) return;
        var id = ids[0];
        if (id.StartsWith("p:", StringComparison.Ordinal))
        {
            var ok = id switch
            {
                "p:e" => Move(() => Proposal.MoveEntry(price)),
                "p:sl" => Proposal.MoveSl(price),
                _ => int.TryParse(id[4..], out var i) && Proposal.MoveTarget(i, price),
            };
            if (!ok) Report(new(false, "That level must stay on its side of the entry"));
            return;
        }
        Run(d => d.Move(ids, price));
    }

    private static bool Move(Action a) { a(); return true; }

    /// <summary>krzyżyk przy poziomie: cel propozycji (p:tpN) albo zlecenie / ochrona pozycji.</summary>
    public void RemoveLevel(string id)
    {
        if (id.StartsWith("p:tp", StringComparison.Ordinal)) { if (int.TryParse(id[4..], out var i)) Proposal.RemoveTarget(i); return; }
        Run(d => d.Remove(id));
    }

    // ───────────────────────── zrzuty i notatki ─────────────────────────
    /// <summary>
    /// Nowe fille od ostatniego sprawdzenia → prośby o zrzut (wejście: fill, wyjście: wiersz zamknięcia). Fille, które zniknęły
    /// (cofnięcie replaya), czyszczą zrzuty i notatki nieistniejących trade'ów razem z plikami.
    /// </summary>
    private void CheckFills()
    {
        if (Broker is not { } b || b.Version == _seenVersion) return;
        _seenVersion = b.Version;
        CheckPropEvents(b);
        var alive = 0;
        List<SimFill>? fresh = null;
        foreach (var f in b.Fills)
        {
            if (_seenFills.Contains(f.Id)) alive++;
            else (fresh ??= []).Add(f);
        }
        if (alive < _seenFills.Count)
        {
            _seenFills.IntersectWith(b.Fills.Select(f => f.Id));
            Notebook.Prune(b, _dir);
            _dirty = true;
        }
        if (fresh is null) return;
        foreach (var f in fresh)
        {
            _seenFills.Add(f.Id);
            if (!ShotsOn) continue;
            if (f.IsEntry) Shots.Request(f.TradeId, f.Id, ShotRecord.Entry, f.TimeUs);
            else if (b.History.FindLast(h => h.ExitFillId == f.Id) is { } c) Shots.Request(c.TradeId, c.Id, ShotRecord.ExitKind, f.TimeUs);
        }
    }

    /// <summary>aparat: zrzut teraz — do otwartej pozycji (aktywny symbol, najświeższa), inaczej do sesji.</summary>
    public void ManualShot()
    {
        if (Broker is not { } b || _dir is null) { Report(new(false, "Open a replay session first")); return; }
        var u = ActiveUnderlying;
        var open = b.Trades.Where(t => string.Equals(Contracts.Get(t.Symbol).Underlying, u, StringComparison.OrdinalIgnoreCase)).MaxBy(t => t.EntryUs)
                   ?? b.Trades.MaxBy(t => t.EntryUs);
        Shots.Request(open?.Id, Notebook.NextManualRef(), ShotRecord.Manual, Math.Max(b.Clock, _ws.TimeUs));
        Report(new(true, open is null ? "Screenshot saved to the session" : "Screenshot saved to the open trade"));
    }

    public void SetNote(string tradeId, string text) { if (Notebook.SetNote(tradeId, text)) { _dirty = true; NotesChanged?.Invoke(); } }
    public void SetSessionNote(string text) { if (Notebook.SetSessionNote(text)) { _dirty = true; NotesChanged?.Invoke(); } }
    /// <summary>Zapis notatek (po pauzie w pisaniu i przy zamknięciu szczegółów).</summary>
    public void SaveNotes() => Save();
    /// <summary>Podsumowanie AI journal TRADE (trades.json: aiSummary).</summary>
    public void SetAiSummary(string tradeId, string? text) { if (Notebook.SetAiSummary(tradeId, text)) { _dirty = true; NotesChanged?.Invoke(); } }
    /// <summary>Notatka zmieniona (ikonka w historii).</summary>
    public event Action? NotesChanged;
    /// <summary>Tuż przed zamknięciem sesji (ostatni zapis).</summary>
    public event Action? Closing;

    // ───────────────────────── tryb prop ─────────────────────────
    /// <summary>Katalog danych (szablony propa w &lt;data&gt;/prop-templates); ustawiany przy starcie apki i w zrzutach.</summary>
    public static string? DataDir { get; set; }
    private PropTemplates? _templates;
    /// <summary>Szablony zasad usera (null = brak katalogu danych).</summary>
    public PropTemplates? Templates => DataDir is null ? null : _templates ??= new PropTemplates(DataDir);

    /// <summary>Pasek statusu propa (null = tryb wyłączony / brak sesji).</summary>
    public PropStatus? PropStatus => Broker is { } b ? Core.Trading.Prop.PropStatus.Of(b) : null;
    public bool PropOn => Broker?.PropOn == true;
    /// <summary>Czy konto ma już trade'y / zlecenia (start albo reset challenge'u je kasuje — UI pyta o zgodę).</summary>
    public bool AccountTouched => Broker is { } b && (b.History.Count > 0 || b.Trades.Count > 0 || b.Orders.Count > 0);

    /// <summary>Włącza tryb prop i startuje challenge (saldo = wielkość konta, historia od zera).</summary>
    public bool StartProp(PropRules rules) => PropReset(() => Broker!.StartProp(rules), "Prop mode on - challenge started");

    /// <summary>Reset challenge: stan propa i saldo do startu.</summary>
    public bool ResetChallenge() => PropReset(() => Broker!.ResetChallenge(), "Challenge reset");

    /// <summary>Nowe zasady bez resetu (ta sama wielkość konta); inna wielkość konta = start od nowa.</summary>
    public bool UpdatePropRules(PropRules rules)
    {
        if (Broker is not { } b) { Report(new(false, "Open a replay session first")); return false; }
        if (!b.PropOn || (rules.AccountSize is { } size && Math.Abs(size - b.StartBalance) > 1e-9)) return StartProp(rules);
        b.SetClock(Math.Max(b.Clock, _ws.TimeUs));
        b.UpdatePropRules(rules);
        _seenPropEvents = b.Prop?.Events.Count ?? 0;
        _dirty = true; Save();
        Report(new(true, "Prop rules updated"));
        return true;
    }

    public void StopProp()
    {
        if (Broker is not { } b || !b.PropOn) return;
        b.StopProp();
        _seenPropEvents = 0;
        _dirty = true; Save();
        Report(new(true, "Prop mode off"));
    }

    private bool PropReset(Action reset, string message)
    {
        if (Broker is not { } b) { Report(new(false, "Open a replay session first")); return false; }
        var t = _ws.TimeUs;
        b.SetClock(Math.Max(b.Clock, t));
        reset();
        Account.StartBalance = b.StartBalance;
        _feed?.Reset(t, _ws.Charts.Select(c => c.Instrument.UiName).Distinct().ToList());
        _seenFills.Clear(); _seenVersion = b.Version;
        Notebook.Prune(b, _dir);
        _seenPropEvents = b.Prop?.Events.Count ?? 0;
        _dirty = true; Save();
        Report(new(true, message));
        return true;
    }

    /// <summary>Nowe zdarzenia propa (naruszenie, blokada, zdany, oblany) → komunikat w Trade panelu; cofnięcie tylko zmniejsza licznik.</summary>
    private void CheckPropEvents(SimBroker b)
    {
        var ev = b.Prop?.Events;
        var n = ev?.Count ?? 0;
        if (n > _seenPropEvents && ev is not null)
        {
            var last = ev[^1];
            if (last.Kind != PropEventKind.Started) { Message = last.Text; MessageIsError = last.Kind is PropEventKind.Failed or PropEventKind.DailyLimit; }
        }
        _seenPropEvents = n;
    }

    internal void ShowTrade(ClosedTrade t) => ShowTradeRequested?.Invoke(Contracts.Get(t.Symbol).Underlying, t.EntryUs, t.ExitUs);

    /// <summary>Linie wykresu underlyingu (propozycja, zlecenia, pozycje).</summary>
    public IReadOnlyList<LevelLine> Lines(string underlying) => Desk?.Lines(underlying, Proposal) ?? [];

    /// <summary>Pudełka wykresu underlyingu (propozycja, zlecenia, pozycje, zamknięte trade'y sesji).</summary>
    public IReadOnlyList<TradeBox> Boxes(string underlying) => Desk?.Boxes(underlying, Proposal) ?? [];

    /// <summary>Wykonania na underlyingu (markery na świecach).</summary>
    public IEnumerable<SimFill> Fills(string underlying) =>
        Broker?.Fills.Where(f => string.Equals(Contracts.Get(f.Symbol).Underlying, underlying, StringComparison.OrdinalIgnoreCase)) ?? [];

    /// <summary>Źródło cen symulatora: ticki z replaya (te same pliki dni co wykres) i M1 wykresu tego symbolu.</summary>
    internal static SimSource? SourceOf(Instrument inst, ITickDayProvider? ticks, M1Bar[]? m1, long tickStartSec) =>
        m1 is null ? null : new SimSource(ticks, m1, tickStartSec * 1_000_000L);
}
