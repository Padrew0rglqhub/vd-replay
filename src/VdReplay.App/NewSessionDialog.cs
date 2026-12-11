using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.App;

/// <summary>Co okno Nowa sesja przekazuje do utworzenia sesji.</summary>
public sealed record NewSessionRequest(
    string Name, string Symbol, long StartUs, long? EndUs, double Balance, List<string> Tags, string? Workspace,
    bool Blind, double Commission, int SlippageTicks, PropRules? Prop, int MaxContracts, bool RthSkip);

/// <summary>Otoczenie okna: dni z danymi, workspace'y, bieżące ustawienia zębatka (skróty w More options), katalog danych (presety, szablony prop).</summary>
public sealed class NewSessionContext
{
    public required string Symbol { get; init; }
    public required Func<string, SortedSet<DateOnly>> Days { get; init; }
    public required Func<NewSessionRequest, Task> Create { get; init; }
    public string? DataDir { get; init; }
    public IReadOnlyList<string> Workspaces { get; init; } = [];
    public string? ActiveWorkspace { get; init; }
    public int MaxContracts { get; init; } = 10;
    public bool RthSkip { get; init; } = true;
    /// <summary>Domyślna prowizja i poślizg z ustawień (Trading (SIM)).</summary>
    public double DefaultCommission { get; init; }
    public int DefaultSlippageTicks { get; init; }
    /// <summary>Ile sesji blind już jest (nazwa domyślna „NQ blind #n”).</summary>
    public int BlindSessions { get; init; }
    /// <summary>„Get more data…” — okno Get data (e7f).</summary>
    public Action<string>? GetData { get; init; }
    public Random Random { get; init; } = new();
}

/// <summary>
/// Nowa sesja (e7g, makieta nowa-sesja-v1): zakładki Backtesting / Prop firm, strony Basics / More options / Prop rules, presety.
/// Logika i walidacja tutaj, widok budowany w kodzie (<see cref="Views.NewSessionView"/>), który przebudowuje się po <see cref="Changed"/>.
/// Pola tekstowe zmieniają stan bez przebudowy (fokus zostaje); kliknięcia — z przebudową.
/// </summary>
public sealed class NewSessionDialog : DialogBase
{
    public static readonly double[] BalanceChoices = [10_000, 50_000, 100_000, 150_000];
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly NewSessionContext _ctx;
    private readonly Dictionary<string, SortedSet<DateOnly>> _cache = [];
    private readonly SessionPresets? _presets;
    private bool _nameEdited;
    private string _name = "";

    public NewSessionDialog(NewSessionContext ctx)
    {
        _ctx = ctx;
        Symbol = Instrument.All.Any(i => i.UiName == ctx.Symbol) ? ctx.Symbol : Instrument.All[0].UiName;
        Workspace = ctx.ActiveWorkspace ?? ctx.Workspaces.FirstOrDefault();
        MaxContractsText = ctx.MaxContracts.ToString(Inv);
        RthSkip = ctx.RthSkip;
        CommissionText = ctx.DefaultCommission > 0 ? ctx.DefaultCommission.ToString("0.##", Inv) : "";   // ustawienia → Trading (SIM)
        SlippageText = ctx.DefaultSlippageTicks.ToString(Inv);
        _presets = ctx.DataDir is null ? null : new SessionPresets(ctx.DataDir);
        Templates = ctx.DataDir is null ? null : new PropTemplates(ctx.DataDir);
        Calendar.SelectionChanged += () => { if (Calendar.Selected is { } d) SetDay(d, random: false); };
        EndCalendar.SelectionChanged += () => { if (EndCalendar.Selected is { } d) { EndDay = d; Error = ""; Changed?.Invoke(); } };
        ApplySymbol();
    }

    /// <summary>Stan się zmienił po akcji (widok przebudowuje się).</summary>
    public event Action? Changed;

    // ───────────────────────── stan ─────────────────────────
    public SessionKind Kind { get; private set; }
    /// <summary>Strona z lewej kolumny: 0 Basics, 1 More options, 2 Prop rules.</summary>
    public int Page { get; private set; }
    public string Name { get => _name; set { _name = value; _nameEdited = true; } }
    /// <summary>Indeks w <see cref="BalanceChoices"/>; -1 = Custom.</summary>
    public int BalanceIndex { get; private set; } = 1;
    public string CustomBalanceText { get; set; } = "";
    public string TagsText { get; set; } = "";
    public string Symbol { get; private set; }
    public DateOnly? Day { get; private set; }
    public bool RandomPicked { get; private set; }
    public StartFrom StartFrom { get; private set; } = StartFrom.RthOpen;
    public string ExactTimeText { get; set; } = "09:30";
    public bool EndCustom { get; private set; }
    public DateOnly? EndDay { get; private set; }
    public string? Workspace { get; private set; }
    public bool Blind { get; private set; }
    public string CommissionText { get; set; } = "";
    public string SlippageText { get; set; } = "0";
    public string MaxContractsText { get; set; }
    public bool RthSkip { get; private set; }
    public PropRules Prop { get; private set; } = new();
    public PropTemplates? Templates { get; }
    public string? TemplateName { get; private set; }
    public string? PresetName { get; private set; }
    public string Info { get; private set; } = "";

    public CalendarModel Calendar { get; } = new();
    public CalendarModel EndCalendar { get; } = new();
    public IReadOnlyList<string> Workspaces => _ctx.Workspaces;
    public IReadOnlyList<SessionPreset> Presets => _presets?.List() ?? [];
    public bool IsProp => Kind == SessionKind.PropFirm;
    public SortedSet<DateOnly> AvailableDays => Days(Symbol);
    public Instrument Inst => Instrument.ByUiName(Symbol);

    /// <summary>Saldo z kafelka albo z pola Custom (null = złe pole).</summary>
    public double? Balance => BalanceIndex >= 0 ? BalanceChoices[BalanceIndex] : ParseMoney(CustomBalanceText);

    /// <summary>Zakres danych instrumentu: „ticks 2023-01-02 → 2026-11-27 · 961 days”.</summary>
    public string RangeText(string symbol)
    {
        var d = Days(symbol);
        var kind = Instrument.ByUiName(symbol).DataKind == TickDataKind.Quotes ? "quotes" : "ticks";
        return d.Count == 0 ? "no data yet" : $"{kind} {d.Min:yyyy-MM-dd} → {d.Max:yyyy-MM-dd} · {d.Count} trading days";
    }

    /// <summary>Tekst pola Start: data + godzina NY albo „Hidden (random date)”, gdy losowy start w blind mode.</summary>
    public string StartText
    {
        get
        {
            if (Day is not { } d) return "Pick a day";
            if (RandomPicked && Blind) return "Hidden — random date";
            return StartFrom == StartFrom.Exact && !TryExact(out _) ? d.ToString("yyyy-MM-dd", Inv) + " (time?)"
                : NyText(StartUsOf(d));
        }
    }

    public string EndText => !EndCustom ? "Automatic" : EndDay is { } e ? (Blind && RandomPicked ? "Hidden" : e.ToString("yyyy-MM-dd", Inv) + " 17:00 NY") : "Pick the last day";

    public string StartFromText(StartFrom f) => f switch
    {
        StartFrom.RthOpen => $"RTH open ({Inst.RthOpen:hh\\:mm} NY)",
        StartFrom.EthOpen => "ETH open (18:00 NY, day before)",
        _ => "Exact time",
    };

    // ───────────────────────── akcje ─────────────────────────
    public void SetKind(SessionKind k)
    {
        Kind = k;
        if (k == SessionKind.Backtesting && Page == 2) Page = 0;
        Changed?.Invoke();
    }

    public void SetPage(int p) { Page = p == 2 && !IsProp ? 0 : Math.Clamp(p, 0, 2); Changed?.Invoke(); }
    public void SetBalance(int index) { BalanceIndex = Math.Clamp(index, -1, BalanceChoices.Length - 1); Error = ""; Changed?.Invoke(); }
    public void SetStartFrom(StartFrom f) { StartFrom = f; Error = ""; Changed?.Invoke(); }
    public void SetEndCustom(bool on) { EndCustom = on; if (on) FillEndCalendar(); Error = ""; Changed?.Invoke(); }
    public void SetWorkspace(string? w) { Workspace = w; Changed?.Invoke(); }
    public void SetRthSkip(bool on) { RthSkip = on; Changed?.Invoke(); }

    public void SetBlind(bool on)
    {
        Blind = on;
        AutoName();
        Changed?.Invoke();
    }

    public void SelectSymbol(string s)
    {
        if (s == Symbol) return;
        Symbol = s;
        ApplySymbol();
        Changed?.Invoke();
    }

    /// <summary>Random start date: losowy dzień z dostępnych (bez ostatnich dni) i blind mode — nie znasz daty do końca sesji.</summary>
    public void RandomStart()
    {
        if (NewSessionPlan.RandomDay(AvailableDays, _ctx.Random) is not { } d) { Error = $"No {Symbol} data yet"; Changed?.Invoke(); return; }
        Blind = true;
        SetDay(d, random: true);
    }

    private void SetDay(DateOnly d, bool random)
    {
        Day = d; RandomPicked = random; Error = "";
        if (!random) Calendar.Select(d);
        if (EndDay is { } e && e < d) EndDay = null;
        FillEndCalendar();
        AutoName();
        Changed?.Invoke();
    }

    /// <summary>Zasady propa: wczytanie szablonu e7c do formularza.</summary>
    public void LoadTemplate(string name)
    {
        if (Templates?.Find(name) is not { } t) return;
        Prop = t.Rules.Clone();
        TemplateName = t.Name;
        if (Prop.AccountSize is { } size) MatchBalance(size);
        Info = $"Loaded template \"{t.Name}\"";
        Changed?.Invoke();
    }

    /// <summary>Wielkość konta propa = saldo sesji (pole Account balance w Basics).</summary>
    private void MatchBalance(double size)
    {
        var i = Array.FindIndex(BalanceChoices, b => Math.Abs(b - size) < 0.5);
        BalanceIndex = i;
        if (i < 0) CustomBalanceText = size.ToString("0.##", Inv);
    }

    public void SavePreset(string name)
    {
        if (_presets is null || string.IsNullOrWhiteSpace(name)) return;
        try
        {
            _presets.Save(ToPreset(name.Trim()));
            PresetName = name.Trim(); Info = $"Saved preset \"{PresetName}\"";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException) { Error = "Could not save the preset: " + ex.Message; }
        Changed?.Invoke();
    }

    public void LoadPreset(string name)
    {
        if (Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } p) return;
        Kind = p.Kind;
        MatchBalance(p.Balance);
        TagsText = string.Join(", ", p.Tags);
        if (Instrument.All.Any(i => i.UiName == p.Symbol) && p.Symbol != Symbol) { Symbol = p.Symbol; ApplySymbol(); }
        StartFrom = p.StartFrom; ExactTimeText = p.ExactTime;
        if (p.Workspace is { } w && _ctx.Workspaces.Contains(w)) Workspace = w;
        Blind = p.Blind;
        CommissionText = p.Commission > 0 ? p.Commission.ToString("0.##", Inv) : "";
        SlippageText = p.SlippageTicks.ToString(Inv);
        Prop = p.Prop?.Clone() ?? new PropRules();
        if (p.RandomStart) RandomStart();
        PresetName = p.Name; Info = $"Loaded preset \"{p.Name}\""; Error = "";
        AutoName();
        Changed?.Invoke();
    }

    public void DeletePreset(string name)
    {
        try { _presets?.Delete(name); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Error = ex.Message; }
        if (PresetName == name) PresetName = null;
        Changed?.Invoke();
    }

    public SessionPreset ToPreset(string name) => new()
    {
        Name = name, Kind = Kind, Balance = Balance ?? 50_000, Tags = NewSessionPlan.ParseTags(TagsText), Symbol = Symbol,
        StartFrom = StartFrom, ExactTime = ExactTimeText.Trim(), Workspace = Workspace, Blind = Blind, RandomStart = RandomPicked,
        Commission = ParseMoney(CommissionText) ?? 0, SlippageTicks = ParseInt(SlippageText) ?? 0, Prop = IsProp ? Prop.Clone() : null,
    };

    public void GetData() => _ctx.GetData?.Invoke(Symbol);

    /// <summary>Po Get data: zakresy od nowa (nowy instrument / nowe dni).</summary>
    public void RefreshData()
    {
        _cache.Clear();
        ApplySymbol();
        Changed?.Invoke();
    }

    // ───────────────────────── tworzenie ─────────────────────────
    /// <summary>Walidacja i zbudowanie żądania; null = błąd w <see cref="DialogBase.Error"/>.</summary>
    public NewSessionRequest? Build()
    {
        if (Day is not { } day) { Error = AvailableDays.Count == 0 ? $"No {Symbol} data yet - use Get more data…" : "Pick the start day"; return null; }
        if (Balance is not { } bal || bal <= 0) { Error = "Account balance: enter a positive amount"; return null; }
        if (StartFrom == StartFrom.Exact && !TryExact(out _)) { Error = "Start time: use HH:mm (New York)"; return null; }
        var start = StartUsOf(day);
        long? end = null;
        if (EndCustom)
        {
            if (EndDay is not { } e) { Error = "End: pick the last day of the session"; return null; }
            end = NewSessionPlan.EndUs(e);
            if (end <= start) { Error = "End must be after the start"; return null; }
        }
        double comm = 0;
        if (CommissionText.Trim().Length > 0)
        {
            if (ParseMoney(CommissionText) is { } c) comm = c;
            else { Error = "Commission: enter an amount (or leave it empty)"; return null; }
        }
        if (ParseInt(SlippageText) is not { } slip || slip > 100) { Error = "Slippage: whole ticks, 0-100"; return null; }
        if (ParseInt(MaxContractsText) is not { } maxc || maxc < 1 || maxc > 1000) { Error = "Max contracts: 1-1000"; return null; }
        PropRules? prop = null;
        if (IsProp) { prop = Prop.Clone(); prop.AccountSize = bal; }
        var name = string.IsNullOrWhiteSpace(_name) ? DefaultName() : _name.Trim();
        return new NewSessionRequest(name, Symbol, start, end, bal, NewSessionPlan.ParseTags(TagsText), Workspace, Blind, comm, slip, prop, maxc, RthSkip);
    }

    public async Task CreateAsync()
    {
        if (Build() is not { } r) { Changed?.Invoke(); return; }
        CloseAction?.Invoke();
        await _ctx.Create(r);
    }

    // ───────────────────────── wnętrze ─────────────────────────
    private SortedSet<DateOnly> Days(string symbol)
    {
        if (!_cache.TryGetValue(symbol, out var d)) _cache[symbol] = d = _ctx.Days(symbol);
        return d;
    }

    private void ApplySymbol()
    {
        var days = Days(Symbol);
        Error = "";
        var wasRandom = RandomPicked;   // SetAvailable może wywołać SelectionChanged (= wybór ręczny)
        var keep = Day is { } cur && days.Contains(cur) ? cur : SessionDays.DefaultDay(days);
        Calendar.SetAvailable(days, keep);
        Day = Calendar.Selected;
        if (wasRandom && days.Count > 0) { RandomStart(); return; }
        RandomPicked = false;
        FillEndCalendar();
        AutoName();
    }

    private void FillEndCalendar()
    {
        var days = new SortedSet<DateOnly>(AvailableDays.Where(d => Day is not { } s || d >= s));
        EndCalendar.SetAvailable(days, EndDay is { } e && days.Contains(e) ? e : null);
    }

    private long StartUsOf(DateOnly d)
    {
        TryExact(out var t);
        return NewSessionPlan.StartUs(d, StartFrom, t, Inst);
    }

    private bool TryExact(out TimeOnly t) =>
        TimeOnly.TryParseExact(ExactTimeText.Trim(), ["H:mm", "HH:mm"], Inv, DateTimeStyles.None, out t);

    private static string NyText(long us) => MarketTime.ToNewYork(us / 1_000_000).ToString("yyyy-MM-dd HH:mm", Inv) + " NY";

    private string DefaultName() => NewSessionPlan.DefaultName(Symbol, Day, Blind, _ctx.BlindSessions + 1);

    private void AutoName() { if (!_nameEdited) _name = DefaultName(); }

    internal static double? ParseMoney(string s)
    {
        var t = s.Trim().Replace(" ", "").Replace("$", "").Replace(",", "");
        var mult = 1.0;
        if (t.EndsWith('k') || t.EndsWith('K')) { mult = 1000; t = t[..^1]; }
        return double.TryParse(t, NumberStyles.Float, Inv, out var v) && double.IsFinite(v) && v >= 0 ? v * mult : null;
    }

    private static int? ParseInt(string s) => int.TryParse(s.Trim(), NumberStyles.Integer, Inv, out var v) && v >= 0 ? v : null;
}
