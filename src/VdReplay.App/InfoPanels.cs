using System.Diagnostics;
using System.Windows.Threading;
using VdReplay.Core.Calendar;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Time &amp; Sales (Analytics, spec 05 §21): taśma symbolu aktywnego wykresu z ticków z agresorem, tylko do czasu replaya, najnowsze na górze.
/// Sklejanie, filtr wielkości i próg dużej wielkości w <see cref="Options"/> (zapis w workspace). Przeliczenie najwyżej ~10 razy na sekundę.
/// </summary>
public sealed class TimeSalesViewModel : PanelViewModel
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastAt = long.MinValue, _lastCursor = long.MinValue;
    private string _lastSym = "";
    private FootprintStore? _store;
    private bool _disposed;

    public TimeSalesViewModel(ChartWorkspace owner, PanelSpec spec) : base(owner, spec)
    {
        var d = new TimeSalesOptions();
        Options = d with { MinSize = spec.MinSize ?? d.MinSize, BigSize = spec.BigSize ?? d.BigSize, Aggregate = spec.Aggregate ?? d.Aggregate, DelayMs = spec.DelayMs ?? d.DelayMs };
        Refresh(force: true);
    }

    public override string Title => "Time & Sales";
    public TimeSalesOptions Options { get; private set; }
    public IReadOnlyList<TapeRow> Rows { get; private set; } = [];
    public string Symbol { get; private set; } = "";
    public double TickSize { get; private set; } = 0.25;
    /// <summary>Komunikat zamiast taśmy („Loading history…”, „No data for NQ”); pusty = taśma.</summary>
    public string Message { get; private set; } = "";
    /// <summary>Nowe wiersze / komunikat — widok przebudowuje listę.</summary>
    public event Action? RowsChanged;

    public override PanelSpec ToSpec() => new() { Id = Id, Kind = Kind, MinSize = Options.MinSize, BigSize = Options.BigSize, Aggregate = Options.Aggregate, DelayMs = Options.DelayMs };

    public void SetOptions(TimeSalesOptions o)
    {
        Options = o with { MinSize = Math.Max(0, o.MinSize), BigSize = Math.Max(1, o.BigSize), DelayMs = Math.Clamp(o.DelayMs, 1, 60_000) };
        Owner.PanelTouched();
        Refresh(force: true);
    }

    internal override void NotifyFrame() => Refresh(force: false);

    internal void Refresh(bool force)
    {
        if (_disposed) return;
        var chart = Owner.Active;
        var cursor = Owner.TimeUs;
        var sym = chart.Instrument.UiName;
        if (!force && cursor == _lastCursor && sym == _lastSym) return;
        if (!force && _clock.ElapsedMilliseconds - _lastAt < 100 && sym == _lastSym) return;   // przy 10× nie częściej niż 10 / s
        _lastAt = _clock.ElapsedMilliseconds; _lastCursor = cursor; _lastSym = sym;
        Symbol = sym; TickSize = chart.Instrument.TickSize;
        var store = chart.Tape?.Store;
        if (!ReferenceEquals(store, _store))
        {
            if (_store is not null) _store.TicksReady -= OnTicks;
            _store = store;
            if (_store is not null) _store.TicksReady += OnTicks;
        }
        if (store is null || cursor <= 0) { Show([], store is null ? "No data for " + sym : "No replay time"); return; }
        // bieżący dzień UTC; poprzedni tylko, gdy dziś za mało wierszy (w pamięci sklepu mieszczą się 2 dni ticków)
        var today = ReplayEngine.UtcDay(cursor);
        var days = new List<TickDay>(2);
        if (store.HasDay(today))
        {
            if (!store.TryGetTicks(today, out var td)) { store.PrefetchTicks(today); Show([], "Loading history…"); return; }
            days.Add(td);
        }
        var rows = days.Count > 0 ? TimeSales.Latest(days, cursor, Options) : [];
        var prev = ReplayEngine.UtcDay(cursor - 86_400_000_000L);
        if (rows.Count < Options.RowsLimit && store.HasDay(prev))
        {
            if (store.TryGetTicks(prev, out var pd)) { days.Add(pd); rows = TimeSales.Latest(days, cursor, Options); }
            else { store.PrefetchTicks(prev); if (days.Count == 0) { Show([], "Loading history…"); return; } }
        }
        if (days.Count == 0) { Show([], "No data for " + sym); return; }
        Show(rows, rows.Count == 0 ? (Options.MinSize > 1 ? $"No trades ≥ {Options.MinSize}" : "No trades yet") : "");
    }

    private void Show(IReadOnlyList<TapeRow> rows, string message) { Rows = rows; Message = message; RowsChanged?.Invoke(); }

    private void OnTicks(string _) => _ui.BeginInvoke(() => Refresh(force: true), DispatcherPriority.Background);

    public override void Dispose()
    {
        _disposed = true;
        if (_store is not null) _store.TicksReady -= OnTicks;
    }
}

/// <summary>Account overview (Informational, spec 05 §12 w wersji SIM): liczby konta symulatora w czasie replaya, bez pól, których SIM nie ma.</summary>
public sealed class AccountOverviewViewModel(ChartWorkspace owner, PanelSpec spec) : PanelViewModel(owner, spec)
{
    public override string Title => "Account overview";
    public TradingHub Hub => Owner.Trading;
    /// <summary>Bieżący stan konta; null = brak sesji.</summary>
    public AccountSummary? Summary => Hub.Broker is { } b ? AccountSummary.Of(b) : null;
    /// <summary>Klatka replaya albo akcja handlowa — widok odświeża liczby.</summary>
    public event Action? Changed;
    public event Action? Closed;
    internal override void NotifyFrame() => Changed?.Invoke();
    public override void Dispose() => Closed?.Invoke();
}

/// <summary>
/// Account performance (Informational, spec 05 §15 w wersji SIM): krzywa equity i kilka liczb z zamkniętych trade'ów bieżącej sesji
/// (wzór <see cref="SimStats"/> jak trades.json z e6b) oraz rozkład po stronie, sesji (lista sesji z ustawień wykresu) i godzinie wejścia (PL).
/// Historia brokera jest już przycięta do czasu replaya (cofnięcie zdejmuje późniejsze trade'y).
/// </summary>
public sealed class PerformanceViewModel(ChartWorkspace owner, PanelSpec spec) : PanelViewModel(owner, spec)
{
    private (SimBroker?, int, double, double) _key = (null, -1, 0, 0);

    public override string Title => "Account performance";
    public PerformanceReport? Report { get; private set; }
    public double StartBalance { get; private set; }
    public event Action? Changed;
    public event Action? Closed;

    internal override void NotifyFrame() => Refresh(force: false);

    internal void Refresh(bool force)
    {
        var b = Owner.Trading.Broker;
        var key = (b, b?.History.Count ?? -1, b?.Balance ?? 0, b?.StartBalance ?? 0);
        if (!force && key == _key) return;
        _key = key;
        StartBalance = b?.StartBalance ?? 0;
        Report = b is null ? null : PerformanceReport.Of(b.History, b.StartBalance, Owner.ChartOptions.Sessions ?? VdReplay.Core.Charting.ChartOptions.DefaultSessions());
        Changed?.Invoke();
    }

    public override void Dispose() => Closed?.Invoke();
}

/// <summary>Historyczny kalendarz makro wczytywany raz na proces z <c>&lt;dane&gt;/calendar/us-calendar.json</c>; brak pliku = null (panel pokazuje komunikat).</summary>
internal static class NewsCalendar
{
    private static readonly Lock Gate = new();
    private static MacroCalendar? _cal;
    private static bool _tried;
    public static string? DataDir { get; set; }
    public static string FilePath => MacroCalendar.DefaultPath(DataDir ?? SettingsStore.ResolveDataDir(null));

    public static MacroCalendar? Get()
    {
        lock (Gate)
        {
            if (_tried) return _cal;
            _tried = true;
            try { _cal = MacroCalendar.Load(FilePath); } catch (Exception ex) { CrashLog.Write("News calendar", ex); }
            return _cal;
        }
    }
}

/// <summary>
/// News (Informational): historyczny kalendarz makro USA/FF — lista dnia replaya (przewijanie do innych dni), Actual dopiero od chwili publikacji,
/// najbliższe nadchodzące wyróżnione z odliczaniem, filtr ważności (domyślnie średnia + wysoka), przełącznik znaczników wysokiej ważności na wykresie.
/// </summary>
public sealed class NewsViewModel : PanelViewModel
{
    private long _lastSec = long.MinValue;

    public NewsViewModel(ChartWorkspace owner, PanelSpec spec) : base(owner, spec)
    {
        MinImportance = Math.Clamp(spec.MinImportance ?? 0, -1, 1);
        Markers = spec.Markers ?? false;
    }

    public override string Title => "News";
    public MacroCalendar? Calendar => NewsCalendar.Get();
    public int MinImportance { get; private set; }
    public bool Markers { get; private set; }
    /// <summary>Dzień wybrany strzałkami; null = dzień replaya (lista idzie za czasem).</summary>
    public DateOnly? PinnedDay { get; private set; }
    public long NowSec => Owner.TimeUs > 0 ? Math.DivRem(Owner.TimeUs, 1_000_000L, out var r) - (r < 0 ? 1 : 0) : 0;
    public DateOnly ReplayDay => NowSec > 0 ? MacroCalendar.DayPlOf(NowSec) : DateOnly.FromDateTime(DateTime.Today);
    public DateOnly Day => PinnedDay ?? ReplayDay;
    public event Action? Changed;
    public event Action? Closed;

    public IReadOnlyList<MacroEvent> Events => Calendar?.DayPl(Day, MinImportance).ToList() ?? [];
    public MacroEvent? Next => Calendar?.Next(NowSec, MinImportance);

    public override PanelSpec ToSpec() => new() { Id = Id, Kind = Kind, MinImportance = MinImportance, Markers = Markers };

    public void SetMinImportance(int v) { MinImportance = Math.Clamp(v, -1, 1); Owner.PanelTouched(); Touch(); if (Markers) Owner.RedrawCharts(); }
    public void SetMarkers(bool on) { Markers = on; Owner.PanelTouched(); Owner.RedrawCharts(); Touch(); }
    public void Step(int dir)
    {
        if (Calendar?.NeighbourDay(Day, dir, MinImportance) is { } d) { PinnedDay = d == ReplayDay ? null : d; Touch(); }
    }
    public void Follow() { PinnedDay = null; Touch(); }

    private void Touch() { _lastSec = long.MinValue; Changed?.Invoke(); }

    /// <summary>Co sekundę replaya: odliczanie, a w chwili publikacji Actual pojawia się na liście.</summary>
    internal override void NotifyFrame()
    {
        var s = NowSec;
        if (s == _lastSec) return;
        _lastSec = s;
        Changed?.Invoke();
    }

    public override void Dispose() { Closed?.Invoke(); if (Markers) { Markers = false; Owner.RedrawCharts(); } }
}
