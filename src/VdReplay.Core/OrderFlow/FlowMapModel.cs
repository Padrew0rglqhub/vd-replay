using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.OrderFlow;

public sealed record FlowOpen(string Name, double Price, long TimeSec, FlowColor Color);

/// <summary>Serie VWAP po minutach (Time rosnąco); <see cref="V"/>: 0 Azja, 1 Londyn, 2 NY, 3 24H; NaN = brak.</summary>
public sealed class FlowVwaps
{
    public long[] Time = [];
    public double[][] V = [[], [], [], []];

    /// <summary>Wartość serii <paramref name="k"/> z ostatniej minuty o czasie w [fromSec, toSec) albo NaN.</summary>
    public double At(int k, long fromSec, long toSec)
    {
        int lo = 0, hi = Time.Length;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (Time[m] < toSec) lo = m + 1; else hi = m; }
        var i = lo - 1;
        return i >= 0 && Time[i] >= fromSec ? V[k][i] : double.NaN;
    }
}

/// <summary>Wynik Flow map na chwilę odniesienia (czysty model: bez zależności od WPF).</summary>
public sealed class FlowResult
{
    public bool Pending;
    public long RefSec;
    public double Last = double.NaN;
    public FlowSession Which;
    public bool Live;
    public long SessFrom, SessTo;
    public bool Quiet;
    /// <summary>Profil sesji paska (poziomy ticków z kupnem/sprzedażą); null = brak danych.</summary>
    public FootprintBar? Strip;
    public double StripDelta;
    /// <summary>Indeksy (cena / tick) POC, VAH i VAL profilu paska; int.MinValue = brak.</summary>
    public int PocIdx = int.MinValue, VahIdx = int.MinValue, ValIdx = int.MinValue;
    public List<FlowGroup> Groups = [];
    public List<FlowLevel> Levels = [];
    public List<FlowZone> Zones = [];
    public List<FlowOpen> Opens = [];
    public FlowVwaps Vwaps = new();
    /// <summary>Znaczniki sygnałów taśmy z zamkniętych minut dnia (nic z przyszłości kursora).</summary>
    public List<FlowMark> Marks = [];
    /// <summary>Miernik siły z ostatnich zamkniętych minut; null = za mało historii albo wyłączony.</summary>
    public FlowMeter? Meter;
    /// <summary>Stan planu z zamkniętych minut okna planu; null = trener wyłączony. PlanOk = data planu to dzień handlowy kursora.</summary>
    public FlowPlanOut? Plan;
    public bool PlanOk;
    /// <summary>Minuta NY (od północy) kursora.</summary>
    public int EtMinute;
    public long TradingDayFrom;
    /// <summary>Początek okna planu (s UTC) — od niego liczą się wejścia z replaya.</summary>
    public long PlanStartSec;
    public List<FlowFlip> Flips = [];
    /// <summary>Ticki dnia jeszcze się wczytują (flipy): wynik nie jest zapamiętany, kolejna klatka próbuje ponownie.</summary>
    public bool TicksPending;
    /// <summary>Kupno/sprzedaż z ostatnich 10 s taśmy do kursora (tylko w oknie skanu flipów).</summary>
    public (double Buy, double Sell)? Tape10;
}

/// <summary>
/// Liczenie Flow map z magazynu ticków (<see cref="FootprintStore"/>: minuty footprintu) i minut M1 (OHLC, wolumen, delta): nic z przyszłości — w replayu zamknięte minuty tylko przed kursorem,
/// minuta kursora z ticków do T (<see cref="FootprintFeed.Range"/>, <see cref="ReplayEngine.Partial"/>). Zakończone okna (dzień, sesja, tydzień) są liczone raz i pamiętane; okno trwające jest
/// rozszerzane o nowe zamknięte minuty (kolejna klatka dokłada tylko przyrost), minuta w budowie dochodzi osobno. Dni z archiwum wczytują się po jednym w tle (<see cref="FlowResult.Pending"/>).
/// </summary>
public sealed class FlowMapModel(Instrument inst, FootprintFeed feed)
{
    private sealed class Win(long from, bool keep)
    {
        public long Upto = from;
        public readonly FootprintMerger M = new();
        public readonly List<FootprintBar>? Minutes = keep ? [] : null;
        public FootprintBar? Closed; public bool Dirty = true;
    }

    private readonly record struct WinRes(FootprintBar? Bar, IReadOnlyList<FootprintBar> Minutes, FootprintBar? Live);

    private readonly Dictionary<(long, long, bool), Win> _wins = [];
    private readonly Dictionary<(long, long, bool), WinRes> _done = [];
    private readonly Dictionary<long, FlowFin> _fin = [];
    private readonly Dictionary<(long, int), FlowDayAgg> _agg = [];
    private (int Sig, long Ref, long Cursor, M1Bar[] M1, FlowResult R)? _cache;
    private int _lastSig;
    // znaczniki taśmy: liczone przyrostowo tylko dla nowo zamkniętych minut (cofnięcie / zmiana ustawień / nowy dzień = od nowa)
    private long _tDay = -1, _tDone;
    private int _tKey;
    private readonly List<FlowMark> _marks = [];
    private readonly FlowFlipScan _flip = new();
    private bool _stop, _pending;

    /// <summary>Ile razy liczono od początku (testy: ta sama klatka / przewijanie nie liczą ponownie).</summary>
    public int Computations { get; private set; }

    private double Tick => inst.TickSize;

    public FlowResult Compute(FlowMapSettings s, long refSec, ReplayEngine? engine, M1Bar[] m1)
    {
        var baseSig = s.ComputeSignature();
        var sig = HashCode.Combine(baseSig, s.TapeSignature());
        var cur = engine?.CursorUs ?? 0;
        if (_cache is { } c && c.Sig == sig && c.Ref == refSec && c.Cursor == cur && ReferenceEquals(c.M1, m1)) return c.R;
        Computations++;
        if (baseSig != _lastSig) { _fin.Clear(); _agg.Clear(); _lastSig = baseSig; }
        _stop = false; _pending = false;
        var r = new FlowResult { RefSec = refSec };
        Build(s, refSec, engine, m1, r, sig);
        r.Pending = _pending;
        if (!_pending && !r.TicksPending) _cache = (sig, refSec, cur, m1, r);
        if (_wins.Count > 24) { var keep = engine?.OpenMinuteSec ?? refSec; foreach (var k in _wins.Keys.Where(k => k.Item2 <= keep).ToList()) _wins.Remove(k); }
        if (_done.Count > 60) _done.Clear();
        if (_fin.Count > 40) _fin.Clear();
        if (_agg.Count > 40) _agg.Clear();
        return r;
    }

    // ───────────────────────── okna z ticków ─────────────────────────
    private void Advance(Win w, long closedTo)
    {
        if (closedTo <= w.Upto) return;
        var store = feed.Store;
        for (var dayStart = M1Builder.FloorDiv(w.Upto, 86400) * 86400; dayStart < closedTo; dayStart += 86400)
        {
            var dayStr = ReplayEngine.UtcDay(dayStart * 1_000_000L);
            var from = Math.Max(w.Upto, dayStart); var to = Math.Min(closedTo, dayStart + 86400);
            if (!store.HasDay(dayStr)) { w.Upto = to; continue; }
            if (!store.TryGetDay(dayStr, out var bars)) { store.Prefetch(dayStr); _stop = _pending = true; return; }
            int lo = 0, hi = bars.Length;
            while (lo < hi) { var m = (lo + hi) >>> 1; if (bars[m].Time < from) lo = m + 1; else hi = m; }
            for (var q = lo; q < bars.Length && bars[q].Time < to; q++) { w.M.Add(bars[q]); w.Minutes?.Add(bars[q]); w.Dirty = true; }
            w.Upto = to;
        }
    }

    /// <summary>Okno [from, to) do <paramref name="refSec"/>: zamknięte minuty (przyrostowo) + minuta w budowie. Null Bar = brak ticków (albo dni jeszcze się wczytują — wtedy Pending).</summary>
    private WinRes Window(long from, long to, bool keep, long refSec, ReplayEngine? engine)
    {
        var empty = new WinRes(null, [], null);
        if (_stop) return empty;
        var limit = engine?.OpenMinuteSec ?? long.MaxValue;
        var key = (from, to, keep);
        var complete = to <= limit && to <= refSec;
        if (complete && _done.TryGetValue(key, out var d)) return d;
        var closedTo = Math.Min(Math.Min(to, limit), refSec);
        if (!_wins.TryGetValue(key, out var w) || w.Upto > closedTo) _wins[key] = w = new Win(from, keep);
        Advance(w, closedTo);
        if (_stop) return empty;
        FootprintBar? live = null;
        var liveTo = Math.Min(to, refSec);
        if (engine is not null && liveTo > limit && limit >= from)
        {
            live = feed.Range(limit, liveTo, engine, out var pend);
            if (pend) { _stop = _pending = true; return empty; }
        }
        if (w.Dirty) { w.Closed = w.M.IsEmpty ? null : w.M.ToBar(from); w.Dirty = false; }
        var total = w.Closed;
        if (live is not null)
        {
            var m2 = new FootprintMerger();
            if (w.Closed is not null) m2.Add(w.Closed);
            m2.Add(live);
            total = m2.ToBar(from);
        }
        var res = new WinRes(total, w.Minutes ?? (IReadOnlyList<FootprintBar>)[], live);
        if (complete) { _done[key] = res; _wins.Remove(key); }
        return res;
    }

    // ───────────────────────── minuty M1 ─────────────────────────
    /// <summary>M1 o czasie z [from, to) (posortowane) — kopia.</summary>
    private static M1Bar[] Slice(M1Bar[] m1, long from, long to)
    {
        int lo = 0, hi = m1.Length;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (m1[m].Time < from) lo = m + 1; else hi = m; }
        int a = lo; hi = m1.Length;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (m1[m].Time < to) lo = m + 1; else hi = m; }
        return a >= lo ? [] : m1[a..lo];
    }

    private static M1Bar[] WithPartial(M1Bar[] closed, M1Bar? partial, long from, long refSec)
        => partial is { } p && p.Time >= from && p.Time < refSec && (closed.Length == 0 || p.Time > closed[^1].Time) ? [.. closed, p] : closed;

    // ───────────────────────── model ─────────────────────────
    private void Build(FlowMapSettings s, long refSec, ReplayEngine? engine, M1Bar[] m1, FlowResult r, int sig)
    {
        var tick = Tick;
        var limit = engine?.OpenMinuteSec ?? long.MaxValue;
        var cut = Math.Min(refSec, limit);
        var partial = engine?.Partial;
        var days = FlowSessions.Days(inst, refSec - 17 * 86400, refSec + 2 * 86400);
        var ci = FlowSessions.CurrentIndex(days, refSec);
        if (ci < 0) return;
        var day = days[ci];

        // minuty bieżącego dnia (z rozgrzewką 3 h dla średniej |delty|); zamknięte osobno — strefy oceniają tylko zamknięte
        var warm = Slice(m1, day.From - 3 * 3600, cut);
        var closedAll = warm;
        var all = WithPartial(warm, partial, day.From - 3 * 3600, refSec);
        if (all.Length == 0) return;
        r.Last = all[^1].Close;
        var dayBars = all.Where(b => b.Time >= day.From).ToArray();
        var agg = FlowDayAgg.Build(dayBars, inst, s);

        // ── sesja paska ──
        var inNy = refSec >= day.RthOpen && refSec < day.RthClose;
        r.Which = s.Show == FlowSession.Active ? (inNy ? FlowSession.NewYork : FlowSession.Globex) : s.Show;
        FlowDay sd = day;
        if (r.Which == FlowSession.NewYork && refSec < day.RthOpen && ci > 0) sd = days[ci - 1];
        r.SessFrom = r.Which == FlowSession.Globex ? sd.From : sd.RthOpen;
        r.SessTo = r.Which == FlowSession.Globex ? sd.RthOpen : sd.RthClose;
        r.Live = refSec >= r.SessFrom && refSec < r.SessTo;
        var sess = Window(r.SessFrom, r.SessTo, true, refSec, engine);
        var on = r.Which == FlowSession.Globex ? sess : Window(day.From, day.RthOpen, true, refSec, engine);
        if (_pending) return;
        r.Strip = sess.Bar;
        if (sess.Bar is { Levels.Length: > 0 } sb)
        {
            r.StripDelta = sb.Buy - sb.Sell;
            var p = VolumeProfile.Build(sb, VaField.Volume, 1, 70);
            if (p.Poc >= 0) { r.PocIdx = p.Idx[p.Poc]; r.VahIdx = p.Idx[p.Vah]; r.ValIdx = p.Idx[p.Val]; }
            r.Quiet = r.Live && s.QuietMins > 0 && (refSec - r.SessFrom) / 60 < s.QuietMins;
            r.Groups = FlowLogic.Groups(sb.Levels, tick, s, r.Quiet);
            if (s.MarkCandles && r.Groups.Count > 0)
            {
                IEnumerable<FootprintBar> mins = sess.Live is null ? sess.Minutes : sess.Minutes.Append(sess.Live);
                FlowLogic.Contributors(r.Groups, mins, tick, s);
            }
        }

        // ── profile zakończone: poprzedni dzień RTH, poprzedni tydzień, bieżący tydzień ──
        FlowFin? pd = null, pw = null;
        for (var i = ci; i >= 0; i--)
            if (days[i].RthClose <= cut) { pd = Fin(days[i].RthOpen, days[i].RthClose, days[i].RthOpen, true, m1, s, refSec, engine); break; }
        var wk = day.WeekKey;
        var prevKey = days.Where(d => d.WeekKey < wk).Select(d => d.WeekKey).DefaultIfEmpty(-1).Max();
        var pwDays = days.Where(d => d.WeekKey == prevKey).ToList();
        if (pwDays.Count > 0) pw = WeekFin(pwDays, m1, s, refSec, engine);
        (double Vah, double Poc, double Val)? cw = null;
        long weekFrom = days.Where(d => d.WeekKey == wk).Min(d => d.From);
        if (s.ShowCw)
        {
            var mg = new FootprintMerger();
            foreach (var d in days.Where(d => d.WeekKey == wk && d.From <= refSec))
            {
                var wr = Window(d.From, d.To, false, refSec, engine);
                if (wr.Bar is not null) mg.Add(wr.Bar);
            }
            if (!_pending && !mg.IsEmpty) cw = FlowLogic.Value(mg.ToBar(weekFrom), tick);
        }
        if (_pending) return;
        var onVa = FlowLogic.Value(on.Bar, tick);

        // ── poziomy ──
        var L = r.Levels;
        FlowLevel Add(double price, string name, int rank, FlowColor col, long start, bool zone) { var l = new FlowLevel { Price = price, Name = name, Rank = rank, Color = col, StartSec = start, ZoneSrc = zone }; L.Add(l); return l; }
        if (pd is { Has: true })
        {
            Add(pd.O, "PDO", 1, FlowColor.Day, pd.StartSec, false); Add(pd.H, "PDH", 1, FlowColor.Day, pd.StartSec, true);
            Add(pd.L, "PDL", 1, FlowColor.Day, pd.StartSec, true); Add(pd.C, "PDC", 1, FlowColor.Day, pd.StartSec, false);
            Add(pd.Vah, "PDVAH", 2, FlowColor.Value, pd.StartSec, true); Add(pd.Poc, "PDPOC", 2, FlowColor.Value, pd.StartSec, true); Add(pd.Val, "PDVAL", 2, FlowColor.Value, pd.StartSec, true);
        }
        if (pw is { Has: true })
        {
            Add(pw.O, "PWO", 1, FlowColor.Day, pw.StartSec, false); Add(pw.H, "PWH", 1, FlowColor.Day, pw.StartSec, true);
            Add(pw.L, "PWL", 1, FlowColor.Day, pw.StartSec, true); Add(pw.C, "PWC", 1, FlowColor.Day, pw.StartSec, false);
            Add(pw.Vah, "PWVAH", 2, FlowColor.Value, pw.StartSec, true); Add(pw.Poc, "PWPOC", 2, FlowColor.Value, pw.StartSec, true); Add(pw.Val, "PWVAL", 2, FlowColor.Value, pw.StartSec, true);
        }
        if (cw is { } c)
        {
            Add(c.Vah, "CWVAH", 3, FlowColor.Cw, weekFrom, false); Add(c.Poc, "CWPOC", 3, FlowColor.Cw, weekFrom, false); Add(c.Val, "CWVAL", 3, FlowColor.Cw, weekFrom, false);
        }
        if (agg.OnHas)
        {
            Add(agg.OnH, "ONH", 1, FlowColor.Day, agg.OnStart, true); Add(agg.OnL, "ONL", 1, FlowColor.Day, agg.OnStart, true);
            if (onVa is { } v)
            {
                Add(v.Vah, "ONVAH", 2, FlowColor.Overnight, agg.OnStart, false); Add(v.Poc, "ONPOC", 2, FlowColor.Overnight, agg.OnStart, false); Add(v.Val, "ONVAL", 2, FlowColor.Overnight, agg.OnStart, false);
            }
        }
        string[] sesN = ["Asia", "LDN", "NY"]; FlowColor[] sesC = [FlowColor.Asia, FlowColor.London, FlowColor.Ny];
        for (var i = 0; i < 3; i++)
            if (agg.IbDone[i]) { Add(agg.IbH[i], sesN[i] + " IBH", 1, FlowColor.Day, agg.IbT[i], true); Add(agg.IbL[i], sesN[i] + " IBL", 1, FlowColor.Day, agg.IbT[i], true); }
        if (s.ShowOr)
            for (var i = 0; i < 3; i++)
                if (agg.OrDone[i]) { Add(agg.OrH[i], sesN[i] + " ORH", 2, sesC[i], agg.OrT[i], false); Add(agg.OrL[i], sesN[i] + " ORL", 2, sesC[i], agg.OrT[i], false); }
        if (s.ShowOpens)
        {
            for (var i = 0; i < 3; i++)
                if (agg.OpenT[i] >= 0) { Add(agg.OpenP[i], sesN[i] + " Open", 2, sesC[i], agg.OpenT[i], false); r.Opens.Add(new FlowOpen(sesN[i] + " open", agg.OpenP[i], agg.OpenT[i], sesC[i])); }
            if (agg.OpenT[3] >= 0) { Add(agg.OpenP[3], "Globex Open", 2, FlowColor.Day, agg.OpenT[3], false); r.Opens.Add(new FlowOpen("Globex open", agg.OpenP[3], agg.OpenT[3], FlowColor.Day)); }
        }
        if (s.ShowVwaps)
        {
            r.Vwaps = VwapSeries(days, ci, s, m1, partial, cut, refSec);
            var n = r.Vwaps.Time.Length - 1;
            if (n >= 0)
            {
                string[] vn = ["Asia VWAP", "LDN VWAP", "NY VWAP", "24H VWAP"]; FlowColor[] vc = [FlowColor.Asia, FlowColor.London, FlowColor.Ny, FlowColor.Day];
                for (var k = 0; k < 4; k++) if (!double.IsNaN(r.Vwaps.V[k][n])) Add(r.Vwaps.V[k][n], vn[k], 3, vc[k], -1, false);
            }
        }
        foreach (var (price, label) in FlowLogic.ParseExtra(s.PlanLevels))
            L.Add(new FlowLevel { Price = price, Name = label, Rank = 0, Color = FlowColor.Plan, StartSec = -1, ZoneSrc = true, Plan = true });

        // ── strefy: tylko zamknięte minuty dnia (w replayu bez minuty w budowie) ──
        if (s.ShowZones)
        {
            var fb = new List<FlowBar>(dayBars.Length);
            double sum = 0; var q = new Queue<double>();
            var all0 = closedAll;
            foreach (var b in all0)
            {
                var d = b.Buy - b.Sell; q.Enqueue(Math.Abs(d)); sum += Math.Abs(d);
                if (q.Count > 30) sum -= q.Dequeue();
                if (b.Time >= day.From) fb.Add(new FlowBar(b.Time, b.High, b.Low, b.Close, d, sum / q.Count));
            }
            r.Zones = FlowLogic.BuildZones(pd, pw, L, r.Groups, g => g.Contrib.Count > 0 ? MarketTime.ToNewYork(g.Contrib[0].Time).ToString("HH:mm") : "", fb, r.Last, s);
        }

        BuildTape(s, r, day, closedAll, refSec, engine, sig);
    }

    // ───────────────────────── taśma, miernik, plan, flipy ─────────────────────────
    private static int FpIndex(IReadOnlyList<FootprintBar> list, long time)
    {
        int lo = 0, hi = list.Count - 1;
        while (lo <= hi) { var m = (lo + hi) >>> 1; var t = list[m].Time; if (t == time) return m; if (t < time) lo = m + 1; else hi = m - 1; }
        return -1;
    }

    /// <summary>Wszystko tu bierze wyłącznie zamknięte minuty (przed minutą kursora) i ticki ≤ kursor; znaczniki dochodzą przyrostowo po jednej zamkniętej minucie.</summary>
    private void BuildTape(FlowMapSettings s, FlowResult r, FlowDay day, M1Bar[] closed, long refSec, ReplayEngine? engine, int sig)
    {
        var tradingDate = MarketTime.ToNewYork(day.RthOpen);
        var off = (long)(tradingDate - DateTime.UnixEpoch).TotalSeconds - day.RthOpen;      // przesunięcie NY od UTC w tym dniu
        long EtMinOf(long sec) => (((sec + off) / 60) % 1440 + 1440) % 1440;
        var etMid = day.RthOpen - (((day.RthOpen + off) % 86400 + 86400) % 86400);
        r.EtMinute = (int)EtMinOf(engine?.OpenMinuteSec ?? refSec); r.TradingDayFrom = day.From; r.PlanStartSec = etMid + s.PStart * 60L;
        var dayIdx = 0;
        { int lo = 0, hi = closed.Length; while (lo < hi) { var m = (lo + hi) >>> 1; if (closed[m].Time < day.From) lo = m + 1; else hi = m; } dayIdx = lo; }

        // ── sygnały taśmy + miernik (z serii zamkniętych minut) ──
        var needTape = s.TapeAlerts && s.ShowZones;
        if ((needTape || s.ShowMeter) && closed.Length > 0)
        {
            IReadOnlyList<FootprintBar> mins = [];
            if (needTape)
            {
                var wr = Window(day.From, day.To, true, refSec, engine);
                if (_pending) return;
                mins = wr.Minutes;
            }
            var key = HashCode.Combine(sig, 1);
            if (_tDay != day.From || _tKey != key || closed[^1].Time < _tDone) { _marks.Clear(); _tDone = day.From - 1; _tDay = day.From; _tKey = key; }
            var q = FlowSeries.From(closed, t => t > _tDone && needTape ? (FpIndex(mins, t) is var ix and >= 0 ? mins[ix] : null) : null);
            if (needTape)
            {
                var zq = FlowTape.Qualifying(r.Zones, s);
                for (var bi = Math.Max(dayIdx, 21); bi < q.Count; bi++)
                {
                    if (q.Time[bi] <= _tDone) continue;
                    if (zq.Count > 0 && FlowTape.Signal(q, bi, dayIdx, zq, s) is { } mk) _marks.Add(mk);
                    _tDone = q.Time[bi];
                }
                if (_marks.Count > 40) _marks.RemoveRange(0, _marks.Count - 40);
                r.Marks = [.. _marks];
            }
            if (s.ShowMeter && q.Count > 0) r.Meter = FlowTape.Meter(q, q.Count - 1, s);
        }
        else { _marks.Clear(); _tDay = -1; }

        // ── plan (tylko zamknięte minuty okna planu; data planu = dzień handlowy kursora, nie zegar komputera) ──
        if (s.ShowCoach)
        {
            r.PlanOk = s.PlanDate.Trim() == tradingDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var cfg = FlowPlanCfg.From(s);
            if (r.PlanOk)
            {
                var m = new List<int>(); var h = new List<double>(); var l = new List<double>(); var c = new List<double>();
                for (var i = dayIdx; i < closed.Length; i++)
                {
                    var bm = (int)EtMinOf(closed[i].Time);
                    if (bm >= s.PStart && bm < s.PEnd) { m.Add(bm); h.Add(closed[i].High); l.Add(closed[i].Low); c.Add(closed[i].Close); }
                }
                r.Plan = FlowPlan.Run(m, h, l, c, cfg);
            }
            else r.Plan = new FlowPlanOut();
        }

        // ── silne flipy: ticki 09:00–13:05 NY do kursora ──
        if (s.ShowFlips || s.ShowCoach)
        {
            long fromUs = (etMid + 9 * 3600L) * 1_000_000L, endUs = (etMid + 13 * 3600L + 300) * 1_000_000L;
            var curUs = engine is null ? refSec * 1_000_000L : engine.CursorUs;
            var toUs = Math.Min(endUs, curUs);
            if (toUs >= fromUs)
            {
                var dayStr = ReplayEngine.UtcDay(fromUs);
                var store = feed.Store;
                if (store.HasDay(dayStr))
                {
                    if (!store.TryGetTicks(dayStr, out var td)) { store.PrefetchTicks(dayStr); r.TicksPending = true; }
                    else
                    {
                        if (!_flip.Matches(td, s.FlipPct, s.FlipMin) || !_flip.CanAdvanceTo(toUs)) _flip.Reset(td, s.FlipPct, s.FlipMin);
                        _flip.Advance(fromUs, toUs, (int)off);
                        if (s.ShowFlips) r.Flips = [.. _flip.Flips];
                        if (toUs == curUs) r.Tape10 = _flip.TapeAt(toUs);
                    }
                }
            }
        }
    }


    private FlowFin Fin(long from, long to, long startSec, bool rthRule, M1Bar[] m1, FlowMapSettings s, long refSec, ReplayEngine? engine)
    {
        if (_fin.TryGetValue(from, out var f)) return f;
        var w = Window(from, to, false, refSec, engine);
        if (_pending) return new FlowFin();
        var bars = Slice(m1, from, to);
        f = bars.Length > 0 && (!rthRule || bars[0].Time < from + 5 * 60) ? FlowLogic.Finish(w.Bar, bars, Tick, s, startSec) : new FlowFin();
        _fin[from] = f;
        return f;
    }

    private FlowFin WeekFin(List<FlowDay> wd, M1Bar[] m1, FlowMapSettings s, long refSec, ReplayEngine? engine)
    {
        var from = wd.Min(d => d.From); var to = wd.Max(d => d.To);
        if (_fin.TryGetValue(from, out var f)) return f;
        var mg = new FootprintMerger();
        foreach (var d in wd) { var w = Window(d.From, d.To, false, refSec, engine); if (w.Bar is not null) mg.Add(w.Bar); }
        if (_pending) return new FlowFin();
        var bars = Slice(m1, from, to);
        f = bars.Length > 0 && !mg.IsEmpty ? FlowLogic.Finish(mg.ToBar(from), bars, Tick, s, from) : new FlowFin();
        _fin[from] = f;
        return f;
    }

    private FlowVwaps VwapSeries(List<FlowDay> days, int ci, FlowMapSettings s, M1Bar[] m1, M1Bar? partial, long cut, long refSec)
    {
        var res = new FlowVwaps();
        var times = new List<long>(); var v = new List<double>[] { [], [], [], [] };
        for (var i = Math.Max(0, ci - s.VwapDays + 1); i <= ci; i++)
        {
            var d = days[i];
            var done = d.To <= cut;
            FlowDayAgg? a = null;
            if (done && _agg.TryGetValue((d.From, 0), out var hit)) a = hit;
            if (a is null)
            {
                var bars = Slice(m1, d.From, Math.Min(d.To, cut));
                if (i == ci) bars = WithPartial(bars, partial, d.From, refSec);
                a = FlowDayAgg.Build(bars, inst, s);
                if (done) _agg[(d.From, 0)] = a;
            }
            times.AddRange(a.VwTime);
            for (var k = 0; k < 4; k++) v[k].AddRange(a.Vw[k]);
        }
        res.Time = [.. times];
        for (var k = 0; k < 4; k++) res.V[k] = [.. v[k]];
        return res;
    }
}
