using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.Core.Stats;

/// <summary>
/// Aktywność sesji do wyświetlenia: z historii (session.json „Activity”) albo — dla sesji sprzed e7g — SZACUNEK:
/// czas rynku i dni rynkowe z zakresu [start sesji, kursor] w godzinach otwarcia CME; czasu w backteście i ticków nie da się odtworzyć (null = „—”).
/// Stara sesja otwarta po e7g dostaje ten sam zakres jako zasiew (<see cref="SessionActivity.Seeded"/>) i zostaje oznaczona jako szacunek.
/// </summary>
public sealed record ActivityView(bool Estimated, double? BacktestSec, double MarketSec, int MarketDays, IReadOnlyDictionary<string, long>? Ticks,
    IReadOnlyDictionary<string, double> DaySeconds, HashSet<long> MarketDaySet)
{
    public static ActivityView Of(SessionInfo s)
    {
        if (s.Activity is { } a)
        {
            var days = a.MarketDays();
            return new ActivityView(a.Seeded, a.ActiveSec, a.MarketSec, days.Count, a.Ticks, a.Days, days);
        }
        var to = Math.Max(s.CursorUs, s.StartUs);
        var set = new HashSet<long>();
        MarketHours.AddOpenDays(s.StartUs, to, set);
        return new ActivityView(true, null, MarketHours.OpenSeconds(s.StartUs, to), set.Count, null, new Dictionary<string, double>(), set);
    }
}

/// <summary>Jedna sesja na dashboardzie: session.json + trades.json + mfe.json, z trade'ami do statystyk i aktywnością.</summary>
public sealed class SessionEntry
{
    public required SessionInfo Info { get; init; }
    public required string Dir { get; init; }
    public TradesExport? Export { get; init; }
    public required List<StatTrade> Trades { get; init; }
    public required ActivityView Activity { get; init; }
    internal string Stamp { get; init; } = "";

    public string Id => Info.Id;
    public string Name => Info.Name;
    public string Symbol => Info.SymbolsLabel;
    public double StartBalance => Export?.Account.StartBalance ?? SimAccount.DefaultStartBalance;
    public double Balance => Export?.Account.Balance ?? StartBalance;
    public PropExport? Prop => Export?.Prop;
    public string Note => Export?.Session.Note ?? "";
    public IReadOnlyList<string> Tags => Info.Tags ?? [];

    /// <summary>Status propa do listy: Passed / Failed / Active; null = sesja bez prop mode.</summary>
    public string? PropLabel => Prop is not { } p ? null : p.Passed ? "Passed" : p.Failed ? "Failed" : "Active";

    /// <summary>Okres sesji (czas rynku od startu do kursora), np. „08.2026” albo „05–07.2026” albo „2024–2026”.</summary>
    public string Period
    {
        get
        {
            if (Info.DatesHidden) return "blind";   // blind mode: okres odsłania się po końcu sesji
            var a = MarketTime.ToNewYork(Info.StartUs / 1_000_000L); var b = MarketTime.ToNewYork(Math.Max(Info.CursorUs, Info.StartUs) / 1_000_000L);
            if (a.Year == b.Year && a.Month == b.Month) return a.ToString("MM.yyyy", CultureInfo.InvariantCulture);
            if (a.Year == b.Year) return $"{a:MM}–{b:MM}.{b:yyyy}";
            return $"{a:yyyy}–{b:yyyy}";
        }
    }

    /// <summary>Wyszukiwarka listy: nazwa, symbol, tagi, notatka sesji i notatki trade'ów.</summary>
    public bool Matches(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return true;
        q = q.Trim();
        bool Has(string? s) => s is not null && s.Contains(q, StringComparison.OrdinalIgnoreCase);
        return Has(Name) || Has(Symbol) || Tags.Any(Has) || Has(Note) || (Export?.Trades.Any(t => Has(t.Note)) ?? false);
    }
}

/// <summary>
/// Biblioteka sesji dla dashboardu: wczytuje sesje z &lt;data&gt;/sessions i trzyma w pamięci wynik per sesja (klucz = rozmiar i czas zmian
/// session.json, trades.json, mfe.json) — ponowne otwarcie dashboardu czyta z dysku tylko to, co się zmieniło. Statystyki
/// (<see cref="TradeStats"/>) też w cache, per sesja i próg BE.
/// </summary>
public sealed class SessionLibrary(string dataDir)
{
    private readonly Dictionary<string, SessionEntry> _entries = [];
    private readonly Dictionary<(string Id, string Stamp, double Be), TradeStats> _stats = [];
    private (string Stamp, double Be, TradeStats Stats)? _all;

    public string Root { get; } = Path.Combine(dataDir, "sessions");
    public IReadOnlyList<SessionDef>? Sessions { get; set; }
    /// <summary>Rozbicie czasu ostatniego <see cref="Load"/> (log wydajności).</summary>
    public string LastLoad { get; private set; } = "";

    /// <summary>Wszystkie sesje (najpierw ostatnio otwierane). Uszkodzone pliki pomijane.</summary>
    public List<SessionEntry> Load()
    {
        var res = new List<SessionEntry>();
        if (!Directory.Exists(Root)) { _entries.Clear(); return res; }
        var seen = new HashSet<string>();
        long tSession = 0, tTrades = 0, tAct = 0, tGroup = 0; var read = 0;
        var store = new SessionStore(Path.GetDirectoryName(Root)!);
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var id = Path.GetFileName(dir);
            var stamp = StampOf(dir);
            if (_entries.TryGetValue(id, out var have) && have.Stamp == stamp) { res.Add(have); seen.Add(id); continue; }
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var info = store.Load(id);
            if (info is null) continue;
            var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            var ex = SimStore.LoadExport(dir);
            var mfe = MfeCalc.Load(dir);
            var t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            var act = ActivityView.Of(info);
            var t3 = System.Diagnostics.Stopwatch.GetTimestamp();
            var e = new SessionEntry
            {
                Info = info, Dir = dir, Export = ex, Stamp = stamp, Activity = act,
                Trades = ex is null ? [] : StatTrade.FromExport(ex, mfe, id),
            };
            var t4 = System.Diagnostics.Stopwatch.GetTimestamp();
            tSession += t1 - t0; tTrades += t2 - t1; tAct += t3 - t2; tGroup += t4 - t3; read++;
            _entries[id] = e; res.Add(e); seen.Add(id);
        }
        foreach (var k in _entries.Keys.Where(k => !seen.Contains(k)).ToList()) _entries.Remove(k);
        res.Sort((a, b) => b.Info.ModifiedUtc.CompareTo(a.Info.ModifiedUtc));
        static long Ms(long t) => t * 1000 / System.Diagnostics.Stopwatch.Frequency;
        LastLoad = $"read {read}: session.json {Ms(tSession)} ms, trades/mfe {Ms(tTrades)} ms, activity {Ms(tAct)} ms, trades→stats {Ms(tGroup)} ms";
        return res;
    }

    /// <summary>Zapomina sesję (np. po zapisie MFE albo zmianie nazwy) — następne <see cref="Load"/> czyta ją od nowa.</summary>
    public void Invalidate(string id) => _entries.Remove(id);

    public TradeStats StatsOf(SessionEntry e, double be)
    {
        var k = (e.Id, e.Stamp, be);
        if (_stats.TryGetValue(k, out var s)) return s;
        foreach (var old in _stats.Keys.Where(x => x.Id == e.Id).ToList()) _stats.Remove(old);
        return _stats[k] = TradeStats.Of(e.Trades, be, Sessions);
    }

    /// <summary>Statystyki wszystkich sesji razem (trade'y wszystkich sesji, po czasie wyjścia).</summary>
    public TradeStats StatsOfAll(IReadOnlyList<SessionEntry> all, double be)
    {
        var stamp = string.Join("|", all.Select(e => e.Id + ":" + e.Stamp));
        if (_all is { } a && a.Stamp == stamp && a.Be == be) return a.Stats;
        var s = TradeStats.Of(all.SelectMany(e => e.Trades), be, Sessions);
        _all = (stamp, be, s);
        return s;
    }

    private static string StampOf(string dir)
    {
        static string F(string p) { var fi = new FileInfo(p); return fi.Exists ? fi.Length + "@" + fi.LastWriteTimeUtc.Ticks : "-"; }
        return F(Path.Combine(dir, "session.json")) + "/" + F(Path.Combine(dir, SimStore.TradesFile)) + "/" + F(Path.Combine(dir, MfeCalc.FileName));
    }
}

/// <summary>Profil tradera i liczby z górnego rzędu dashboardu, z listy sesji.</summary>
public sealed record ProfileStats(DateTime? Since, int Streak, double? BacktestSec, bool BacktestEstimated, double MarketSec, bool MarketEstimated,
    long Ticks, IReadOnlyDictionary<string, long> TicksBySymbol, int TicksSessions, int Sessions, int ActiveSessions, int Trades, int MarketDays,
    DateOnly? FirstDay, DateOnly? LastDay, double MonthBacktestSec, IReadOnlyList<(int Year, int Month, double Sec)> BacktestByMonth)
{
    /// <summary>
    /// <paramref name="activeCutoff"/>: sesja „aktywna”, gdy otwierana w ostatnich 14 dniach; reszta „zakończona”.
    /// Dni backtestu do passy: dni z historią aktywności; dla starych sesji (szacunek) — dzień utworzenia i ostatniego otwarcia.
    /// </summary>
    public static ProfileStats Of(IReadOnlyList<SessionEntry> all, DateTime nowLocal)
    {
        var today = DateOnly.FromDateTime(nowLocal);
        var days = new HashSet<DateOnly>();
        var byMonth = new Dictionary<(int, int), double>();
        double bt = 0; var btAny = false; var btEst = false; double mk = 0; var mkEst = false;
        var ticks = new Dictionary<string, long>(); var tickSessions = 0;
        var mdays = new HashSet<long>();
        foreach (var e in all)
        {
            var a = e.Activity;
            if (a.BacktestSec is { } s) { bt += s; btAny = true; } else btEst = true;
            mk += a.MarketSec; mkEst |= a.Estimated;
            mdays.UnionWith(a.MarketDaySet);
            if (a.Ticks is { } t) { tickSessions++; foreach (var kv in t) ticks[kv.Key] = ticks.GetValueOrDefault(kv.Key) + kv.Value; }
            foreach (var kv in a.DaySeconds)
            {
                if (!DateOnly.TryParseExact(kv.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || kv.Value <= 0) continue;
                days.Add(d);
                byMonth[(d.Year, d.Month)] = byMonth.GetValueOrDefault((d.Year, d.Month)) + kv.Value;
            }
            if (a.Estimated && e.Info.Activity is null)
            {
                days.Add(DateOnly.FromDateTime(e.Info.CreatedUtc.ToLocalTime()));
                days.Add(DateOnly.FromDateTime(e.Info.ModifiedUtc.ToLocalTime()));
            }
        }
        DateTime? since = all.Count > 0 ? all.Min(e => e.Info.CreatedUtc).ToLocalTime() : null;
        var cutoff = DateTime.UtcNow.AddDays(-14);
        DateOnly? first = mdays.Count > 0 ? MarketHours.DateOf(mdays.Min()) : null;
        DateOnly? last = mdays.Count > 0 ? MarketHours.DateOf(mdays.Max()) : null;
        var months = new List<(int, int, double)>();
        for (var i = 11; i >= 0; i--)
        {
            var m = today.AddMonths(-i);
            months.Add((m.Year, m.Month, byMonth.GetValueOrDefault((m.Year, m.Month))));
        }
        return new ProfileStats(since, VdReplay.Core.Stats.Streak.Of(days, today), btAny ? bt : null, btEst && btAny, mk, mkEst,
            ticks.Values.Sum(), ticks, tickSessions, all.Count, all.Count(e => e.Info.ModifiedUtc >= cutoff), all.Sum(e => e.Trades.Count),
            mdays.Count, first, last, byMonth.GetValueOrDefault((today.Year, today.Month)), months);
    }
}
