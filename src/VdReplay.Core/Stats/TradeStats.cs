using VdReplay.Core.Charting;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Stats;

/// <summary>
/// Trade do statystyk dashboardu: wiersze trades.json z tym samym <c>tradeId</c> (częściowe zamknięcia) złożone w JEDEN trade —
/// P/L i R zsumowane, wejście = najwcześniejsze, wyjście = najpóźniejsze. <see cref="Risk"/> = |wejście − początkowy SL| w punktach ceny;
/// <see cref="MfePts"/> = maks. korzystny ruch od wejścia do wyjścia w punktach (z ticków, <see cref="MfeCalc"/>), null = nie policzono.
/// </summary>
public sealed record StatTrade(string Id, string Symbol, int Side, long EntryUs, long ExitUs, double Pnl, double? R, double Entry, double? Risk,
    double? MfePts = null, string SessionId = "")
{
    public double DurationSec => (ExitUs - EntryUs) / 1e6;
    /// <summary>MFE w R (null bez ryzyka albo bez MFE).</summary>
    public double? MfeR => MfePts is { } m && Risk is > 0 ? m / Risk.Value : null;

    /// <summary>Trade'y z eksportu trades.json, zgrupowane po tradeId, posortowane po wyjściu.</summary>
    public static List<StatTrade> FromExport(TradesExport e, IReadOnlyDictionary<string, double>? mfe = null, string sessionId = "")
    {
        var res = new List<StatTrade>();
        foreach (var g in e.Trades.GroupBy(t => string.IsNullOrEmpty(t.TradeId) ? t.Id : t.TradeId))
        {
            var rows = g.ToList();
            var f = rows.MinBy(r => r.EntryUs)!;
            var rs = rows.Where(r => r.R is not null).ToList();
            double? r = rs.Count > 0 ? rs.Sum(x => x.R!.Value) : null;
            double? risk = f.InitialSl is { } sl && Math.Abs(f.Entry - sl) > 0 ? Math.Abs(f.Entry - sl) : null;
            double? m = mfe is not null && mfe.TryGetValue(g.Key, out var v) ? v : null;
            var sym = Instrument.Canonical(string.IsNullOrEmpty(f.Underlying) ? f.Symbol : f.Underlying);
            res.Add(new StatTrade(g.Key, sym, f.Side == "short" ? -1 : 1, f.EntryUs, rows.Max(x => x.ExitUs), rows.Sum(x => x.Pnl), r, f.Entry, risk, m, sessionId));
        }
        res.Sort((a, b) => a.ExitUs != b.ExitUs ? a.ExitUs.CompareTo(b.ExitUs) : string.CompareOrdinal(a.Id, b.Id));
        return res;
    }
}

public enum Outcome { Win, Loss, Be }

/// <summary>Grupa rozkładu: liczba, W/L/BE, net R i $, średnie R.</summary>
public sealed record Bucket(string Name, int Trades, int Wins, int Losses, double NetR, double NetUsd, int RTrades)
{
    public double WinRate => Trades > 0 ? (double)Wins / Trades : 0;
    public double? AvgR => RTrades > 0 ? NetR / RTrades : null;
    public Bucket Add(StatTrade t, Outcome o) => this with
    {
        Trades = Trades + 1, Wins = Wins + (o == Outcome.Win ? 1 : 0), Losses = Losses + (o == Outcome.Loss ? 1 : 0),
        NetR = NetR + (t.R ?? 0), NetUsd = NetUsd + t.Pnl, RTrades = RTrades + (t.R is null ? 0 : 1),
    };
}

/// <summary>Dzień kalendarza (dzień handlowy CME wyjścia): R, $, liczba trade'ów, wygrane.</summary>
public sealed record DayCell(DateOnly Day, double R, double Usd, int Trades, int Wins);

/// <summary>Punkt krzywej equity (narastająco od 0).</summary>
public readonly record struct EquityPoint(long Us, double R, double Usd);

public enum EquityStep { All, Day, Hour, Min15 }

/// <summary>
/// Statystyki trade'ów dla sesji albo dla wszystkich sesji razem (e7g). Wynik trade'u: R &gt; próg BE = wygrana, R &lt; −próg = strata,
/// |R| ≤ próg = BE (przy progu 0 tylko R = 0); trade bez R — wg znaku P/L. Win rate = wygrane / wszystkie trade'y.
/// Kolejność trade'ów (equity, serie, drawdown) = czas wyjścia (czas rynku).
/// </summary>
public sealed class TradeStats
{
    public const double CouldHaveBeenR = 0.5;
    public IReadOnlyList<StatTrade> Trades { get; }
    public IReadOnlyList<Outcome> Outcomes { get; }
    public double BeThresholdR { get; }

    public int Count => Trades.Count;
    public int Wins { get; } public int Losses { get; } public int Breakeven { get; }
    public int Longs { get; } public int Shorts { get; } public int LongWins { get; } public int ShortWins { get; }
    public double WinRate => Count > 0 ? (double)Wins / Count : 0;
    public double? WinRateLong => Longs > 0 ? (double)LongWins / Longs : null;
    public double? WinRateShort => Shorts > 0 ? (double)ShortWins / Shorts : null;

    public double NetR { get; } public double NetUsd { get; } public int RTrades { get; }
    /// <summary>Profit factor: suma zysków $ / suma strat $ (∞ bez strat, null bez trade'ów); <see cref="ProfitFactorR"/> to samo w R.</summary>
    public double? ProfitFactor { get; } public double? ProfitFactorR { get; }
    public double? ExpectancyR => RTrades > 0 ? NetR / RTrades : null;
    public double? ExpectancyUsd => Count > 0 ? NetUsd / Count : null;

    public double? AvgWinR { get; } public double? AvgLossR { get; } public double? AvgWinUsd { get; } public double? AvgLossUsd { get; }
    public StatTrade? BestR { get; } public StatTrade? WorstR { get; } public StatTrade? BestUsd { get; } public StatTrade? WorstUsd { get; }
    public int MaxWinStreak { get; } public int MaxLossStreak { get; }
    public double? AvgWinStreak { get; } public double? AvgLossStreak { get; }
    public double? AvgDurationSec { get; } public double? AvgWinDurationSec { get; } public double? AvgLossDurationSec { get; }

    /// <summary>Sharpe = średnia / odchylenie standardowe (próbkowe) dziennych sum R, tylko dni handlowe z trade'ami, BEZ annualizacji; null przy &lt; 2 dniach.</summary>
    public double? Sharpe { get; }
    /// <summary>Sortino = średnia dziennych R / odchylenie w dół √(Σ min(r,0)² / n); null bez dni ujemnych albo przy &lt; 2 dniach.</summary>
    public double? Sortino { get; }
    public double MaxDrawdownR { get; } public double MaxDrawdownUsd { get; }

    /// <summary>RR średnie = średnie zrealizowane R wygranych; max = najwyższe zrealizowane R.</summary>
    public double? AvgRR { get; } public double? MaxRR { get; }
    /// <summary>Ideal RR (MFE): średni i maks. korzystny ruch od wejścia do wyjścia w R (trade'y z policzonym MFE).</summary>
    public double? IdealAvgRR { get; } public double? IdealMaxRR { get; }
    public int MfeKnown { get; }
    /// <summary>Straty, które po drodze były ≥ +0,5 R (mogły skończyć się na BE / w zysku przy SL na BE od +0,5 R).</summary>
    public int CouldHaveBeen { get; }
    /// <summary>Straty, które po drodze były ≥ +1 R.</summary>
    public int LostAfter1R { get; }

    public IReadOnlyDictionary<DateOnly, DayCell> Calendar { get; }
    public IReadOnlyList<double> DailyR { get; }
    public IReadOnlyList<Bucket> ByHour { get; }
    public IReadOnlyList<Bucket> ByWeekday { get; }
    public IReadOnlyList<Bucket> ByMonth { get; }
    public IReadOnlyList<Bucket> BySide { get; }
    public IReadOnlyList<Bucket> BySession { get; }
    public IReadOnlyList<Bucket> BySymbol { get; }

    public static readonly string[] HourNames = BuildHourNames();
    public const string OtherHours = "Other";
    public static readonly string[] WeekdayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    public static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    public static readonly string[] SessionNames = ["Asia", "London", "New York", "Off-session"];

    public static TradeStats Of(IEnumerable<StatTrade> trades, double beThresholdR = 0, IReadOnlyList<SessionDef>? sessions = null) => new(trades, beThresholdR, sessions);

    public static Outcome Classify(StatTrade t, double be)
    {
        if (t.R is { } r) return r > be ? Outcome.Win : r < -be ? Outcome.Loss : Outcome.Be;
        return t.Pnl > 0 ? Outcome.Win : t.Pnl < 0 ? Outcome.Loss : Outcome.Be;
    }

    private TradeStats(IEnumerable<StatTrade> src, double be, IReadOnlyList<SessionDef>? sessions)
    {
        be = Math.Max(0, double.IsFinite(be) ? be : 0);
        BeThresholdR = be;
        var list = src.OrderBy(t => t.ExitUs).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        Trades = list;
        var oc = list.Select(t => Classify(t, be)).ToList();
        Outcomes = oc;
        sessions ??= ChartOptions.DefaultSessions();

        double gwU = 0, glU = 0, gwR = 0, glR = 0, cumR = 0, cumU = 0, peakR = 0, peakU = 0;
        var winR = new List<double>(); var lossR = new List<double>(); var winU = new List<double>(); var lossU = new List<double>();
        var winDur = new List<double>(); var lossDur = new List<double>();
        var runs = new List<(Outcome O, int N)>();
        var hour = HourNames.Append(OtherHours).ToDictionary(n => n, n => new Bucket(n, 0, 0, 0, 0, 0, 0));
        var wd = WeekdayNames.ToDictionary(n => n, n => new Bucket(n, 0, 0, 0, 0, 0, 0));
        var mo = MonthNames.ToDictionary(n => n, n => new Bucket(n, 0, 0, 0, 0, 0, 0));
        var side = new Dictionary<string, Bucket> { ["Long"] = new("Long", 0, 0, 0, 0, 0, 0), ["Short"] = new("Short", 0, 0, 0, 0, 0, 0) };
        var sess = SessionNames.ToDictionary(n => n, n => new Bucket(n, 0, 0, 0, 0, 0, 0));
        var sym = new Dictionary<string, Bucket>();
        var cal = new Dictionary<DateOnly, DayCell>();
        var dayR = new SortedDictionary<long, double>();
        double? mfeSum = null; double? mfeMax = null;

        for (var i = 0; i < list.Count; i++)
        {
            var t = list[i]; var o = oc[i];
            switch (o) { case Outcome.Win: Wins++; break; case Outcome.Loss: Losses++; break; default: Breakeven++; break; }
            if (t.Side > 0) { Longs++; if (o == Outcome.Win) LongWins++; } else { Shorts++; if (o == Outcome.Win) ShortWins++; }
            NetUsd += t.Pnl;
            if (t.R is { } r) { NetR += r; RTrades++; if (r > 0) gwR += r; else glR -= r; }
            if (t.Pnl > 0) gwU += t.Pnl; else glU -= t.Pnl;
            if (o == Outcome.Win) { if (t.R is { } a) winR.Add(a); winU.Add(t.Pnl); winDur.Add(t.DurationSec); }
            else if (o == Outcome.Loss) { if (t.R is { } a) lossR.Add(a); lossU.Add(t.Pnl); lossDur.Add(t.DurationSec); }
            if (runs.Count > 0 && runs[^1].O == o) runs[^1] = (o, runs[^1].N + 1); else runs.Add((o, 1));

            cumR += t.R ?? 0; cumU += t.Pnl;
            peakR = Math.Max(peakR, cumR); peakU = Math.Max(peakU, cumU);
            MaxDrawdownR = Math.Max(MaxDrawdownR, peakR - cumR); MaxDrawdownUsd = Math.Max(MaxDrawdownUsd, peakU - cumU);

            if (t.MfeR is { } m)
            {
                MfeKnown++; mfeSum = (mfeSum ?? 0) + m; mfeMax = Math.Max(mfeMax ?? double.MinValue, m);
                if (o == Outcome.Loss && m >= CouldHaveBeenR) CouldHaveBeen++;
                if (o == Outcome.Loss && m >= 1) LostAfter1R++;
            }

            var hn = HourName(t.EntryUs);
            hour[hn] = hour[hn].Add(t, o);
            var entryDay = MarketHours.DateOf(MarketHours.TradingDay(t.EntryUs));
            var w = WeekdayNames[((int)entryDay.DayOfWeek + 6) % 7];
            wd[w] = wd[w].Add(t, o);
            var mn = MonthNames[entryDay.Month - 1];
            mo[mn] = mo[mn].Add(t, o);
            var sd = t.Side > 0 ? "Long" : "Short";
            side[sd] = side[sd].Add(t, o);
            var sn = SessionOf(t.EntryUs, sessions);
            sess[sn] = sess[sn].Add(t, o);
            sym[t.Symbol] = (sym.GetValueOrDefault(t.Symbol) ?? new Bucket(t.Symbol, 0, 0, 0, 0, 0, 0)).Add(t, o);

            var exitDay = MarketHours.TradingDay(t.ExitUs);
            var dd = MarketHours.DateOf(exitDay);
            var c = cal.GetValueOrDefault(dd) ?? new DayCell(dd, 0, 0, 0, 0);
            cal[dd] = c with { R = c.R + (t.R ?? 0), Usd = c.Usd + t.Pnl, Trades = c.Trades + 1, Wins = c.Wins + (o == Outcome.Win ? 1 : 0) };
            if (t.R is { } rr) dayR[exitDay] = dayR.GetValueOrDefault(exitDay) + rr;
        }

        ProfitFactor = Count == 0 ? null : glU > 0 ? gwU / glU : gwU > 0 ? double.PositiveInfinity : null;
        ProfitFactorR = RTrades == 0 ? null : glR > 0 ? gwR / glR : gwR > 0 ? double.PositiveInfinity : null;
        AvgWinR = Avg(winR); AvgLossR = Avg(lossR); AvgWinUsd = Avg(winU); AvgLossUsd = Avg(lossU);
        AvgDurationSec = Avg(list.Select(t => t.DurationSec).ToList()); AvgWinDurationSec = Avg(winDur); AvgLossDurationSec = Avg(lossDur);
        var withR = list.Where(t => t.R is not null).ToList();
        BestR = withR.MaxBy(t => t.R); WorstR = withR.MinBy(t => t.R);
        BestUsd = list.MaxBy(t => t.Pnl); WorstUsd = list.MinBy(t => t.Pnl);
        var wRuns = runs.Where(x => x.O == Outcome.Win).Select(x => (double)x.N).ToList();
        var lRuns = runs.Where(x => x.O == Outcome.Loss).Select(x => (double)x.N).ToList();
        MaxWinStreak = wRuns.Count > 0 ? (int)wRuns.Max() : 0; MaxLossStreak = lRuns.Count > 0 ? (int)lRuns.Max() : 0;
        AvgWinStreak = Avg(wRuns); AvgLossStreak = Avg(lRuns);
        AvgRR = Avg(winR); MaxRR = withR.Count > 0 ? withR.Max(t => t.R!.Value) : null;
        IdealAvgRR = MfeKnown > 0 ? mfeSum / MfeKnown : null; IdealMaxRR = mfeMax;

        DailyR = dayR.Values.ToList();
        (Sharpe, Sortino) = SharpeSortino(DailyR);

        Calendar = cal;
        ByHour = [.. HourNames.Append(OtherHours).Select(n => hour[n])];
        ByWeekday = [.. WeekdayNames.Select(n => wd[n])];
        ByMonth = [.. MonthNames.Select(n => mo[n])];
        BySide = [side["Long"], side["Short"]];
        BySession = [.. SessionNames.Select(n => sess[n])];
        BySymbol = [.. sym.Values.OrderByDescending(b => b.Trades).ThenBy(b => b.Name, StringComparer.Ordinal)];
    }

    private static double? Avg(List<double> l) => l.Count > 0 ? l.Average() : null;

    /// <summary>Sharpe i Sortino ciągu dziennych wyników (bez annualizacji).</summary>
    public static (double? Sharpe, double? Sortino) SharpeSortino(IReadOnlyList<double> daily)
    {
        var n = daily.Count;
        if (n < 2) return (null, null);
        var mean = daily.Average();
        var sd = Math.Sqrt(daily.Sum(x => (x - mean) * (x - mean)) / (n - 1));
        var down = Math.Sqrt(daily.Sum(x => x < 0 ? x * x : 0) / n);
        return (sd > 0 ? mean / sd : null, down > 0 ? mean / down : null);
    }

    private static string[] BuildHourNames()
    {
        var l = new List<string>();
        for (var m = 9 * 60 + 30; m < 16 * 60; m += 30) l.Add($"{m / 60}:{m % 60:00}");
        return [.. l];
    }

    /// <summary>Kubełek godziny wejścia: 30 min w RTH (9:30–16:00 NY, czas Nowego Jorku z DST), reszta = „Other”.</summary>
    public static string HourName(long us)
    {
        var ny = MarketTime.ToNewYork(FloorSec(us));
        var m = ny.Hour * 60 + ny.Minute;
        if (m < 9 * 60 + 30 || m >= 16 * 60) return OtherHours;
        var b = (m - (9 * 60 + 30)) / 30;
        return HourNames[b];
    }

    /// <summary>
    /// Sesja rynkowa wejścia wg listy sesji z ustawień wykresu (domyślnie Asia 00:00 PL, London 08:00 PL, New York 09:30 NY): ostatnie otwarcie ≤ wejście.
    /// New York kończy się o 16:00 NY (zamknięcie RTH); od 16:00 do otwarcia Azji (i bez pasującej sesji) = Off-session.
    /// </summary>
    public static string SessionOf(long us, IReadOnlyList<SessionDef> sessions)
    {
        var sec = FloorSec(us);
        var (_, k) = TimeSeparators.LastSessionOpen(sec, sessions);
        if (k < 0) return "Off-session";
        var name = sessions[k].Name;
        if (name.Contains("Asia", StringComparison.OrdinalIgnoreCase) || name.Contains("Tokyo", StringComparison.OrdinalIgnoreCase)) return "Asia";
        if (name.Contains("London", StringComparison.OrdinalIgnoreCase) || name.Contains("Europe", StringComparison.OrdinalIgnoreCase)) return "London";
        if (name.Contains("York", StringComparison.OrdinalIgnoreCase) || name.Equals("NY", StringComparison.OrdinalIgnoreCase))
        {
            var ny = MarketTime.ToNewYork(sec);
            return ny.Hour >= 16 ? "Off-session" : "New York";
        }
        return "Off-session";
    }

    private static long FloorSec(long us) => Math.DivRem(us, 1_000_000L, out var rem) - (rem < 0 ? 1 : 0);

    /// <summary>Krzywa equity (narastająco od 0): All = punkt na trade; Day/Hour/15 Min = punkt na koniec kubełka czasu wyjścia (dzień handlowy CME / pełna godzina / 15 min).</summary>
    public List<EquityPoint> Equity(EquityStep step = EquityStep.All)
    {
        var res = new List<EquityPoint>(Count + 1);
        if (Count == 0) return res;
        res.Add(new EquityPoint(Trades[0].EntryUs, 0, 0));
        double r = 0, u = 0;
        long? lastKey = null;
        foreach (var t in Trades)
        {
            r += t.R ?? 0; u += t.Pnl;
            long key = step switch
            {
                EquityStep.Day => MarketHours.TradingDay(t.ExitUs),
                EquityStep.Hour => Math.DivRem(t.ExitUs, 3_600_000_000L, out var _r1) - (_r1 < 0 ? 1 : 0),
                EquityStep.Min15 => Math.DivRem(t.ExitUs, 900_000_000L, out var _r2) - (_r2 < 0 ? 1 : 0),
                _ => long.MinValue,
            };
            var p = new EquityPoint(t.ExitUs, r, u);
            if (step != EquityStep.All && lastKey == key) res[^1] = p; else res.Add(p);
            lastKey = key;
        }
        return res;
    }

    /// <summary>Częstotliwość: trade'y na dzień rynkowy, na tydzień (5 dni rynkowych), na godzinę backtestu, % dni rynkowych bez trade'u.</summary>
    public Frequency FrequencyOf(int marketDays, double? backtestHours)
    {
        var tradeDays = Trades.Select(t => MarketHours.TradingDay(t.EntryUs)).Distinct().Count();
        double? perDay = marketDays > 0 ? (double)Count / marketDays : null;
        return new Frequency(perDay, perDay * 5, backtestHours is > 0 ? Count / backtestHours.Value : null,
            marketDays > 0 ? Math.Clamp(1 - (double)tradeDays / marketDays, 0, 1) : null);
    }

    /// <summary>Trade'y w danym dniu kalendarza (dzień handlowy wyjścia).</summary>
    public List<StatTrade> TradesOn(DateOnly day) => Trades.Where(t => MarketHours.DateOf(MarketHours.TradingDay(t.ExitUs)) == day).ToList();
}

public sealed record Frequency(double? PerMarketDay, double? PerWeek, double? PerBacktestHour, double? DaysWithoutTrade);
