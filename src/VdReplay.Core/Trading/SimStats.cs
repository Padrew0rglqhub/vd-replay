using VdReplay.Core.Charting;

namespace VdReplay.Core.Trading;

/// <summary>Statystyki sesji z zamkniętych trade'ów (port stats.ts; jeden wiersz na zamknięcie, częściowe osobno).</summary>
public sealed record SimStats(
    int Trades, int Wins, int Losses, double WinRate, double NetPnl, double AvgWin, double AvgLoss,
    double? ProfitFactor, double? AvgR, double TotalR, int RTrades, double MaxDrawdown, double MaxDrawdownPct,
    double? Sharpe, double? SharpeAnnual, IReadOnlyList<(long Us, double Balance)> Equity)
{
    public static SimStats Of(IReadOnlyList<ClosedTrade> history, double startBalance, long startUs = 0)
    {
        double grossWin = 0, grossLoss = 0, totalR = 0, balance = startBalance, peak = startBalance, maxDd = 0, maxDdPct = 0;
        int wins = 0, losses = 0, rTrades = 0;
        var returns = new List<double>(history.Count);
        var equity = new List<(long, double)>(history.Count + 1) { (history.Count > 0 ? history[0].EntryUs : startUs, balance) };
        foreach (var h in history)
        {
            if (h.Pnl > 0) { wins++; grossWin += h.Pnl; }
            else if (h.Pnl < 0) { losses++; grossLoss -= h.Pnl; }
            if (h.R is { } r) { totalR += r; rTrades++; }
            returns.Add(h.Pnl / balance);
            balance += h.Pnl;
            equity.Add((h.ExitUs, balance));
            peak = Math.Max(peak, balance);
            if (peak - balance > maxDd) { maxDd = peak - balance; maxDdPct = maxDd / peak; }
        }
        var n = history.Count;
        var mean = n > 0 ? returns.Average() : 0;
        var sd = n > 1 ? Math.Sqrt(returns.Sum(x => (x - mean) * (x - mean)) / (n - 1)) : 0;
        double? pf = n == 0 ? null : grossLoss > 0 ? grossWin / grossLoss : grossWin > 0 ? double.PositiveInfinity : null;
        return new SimStats(n, wins, losses, n > 0 ? (double)wins / n : 0, balance - startBalance,
            wins > 0 ? grossWin / wins : 0, losses > 0 ? -grossLoss / losses : 0, pf,
            rTrades > 0 ? totalR / rTrades : null, totalR, rTrades, maxDd, maxDdPct,
            sd > 0 ? mean / sd : null, AnnualSharpe(history, startBalance), equity);
    }

    /// <summary>Dzień handlowy CME: zmienia się o 17:00 Nowy Jork (niedzielny wieczór należy do poniedziałku). Indeks dni od epoki.</summary>
    public static long TradingDay(long us)
    {
        var sec = Math.DivRem(us, 1_000_000L, out var rem) - (rem < 0 ? 1 : 0);
        var off = (long)MarketTime.NewYork.GetUtcOffset(MarketTime.ToUtc(sec)).TotalSeconds;
        return (long)Math.Floor((sec + off + 7 * 3600) / 86400.0);
    }

    /// <summary>P/L zamknięć w dniu handlowym CME, w którym leży <paramref name="us"/>.</summary>
    public static double DayPnl(IReadOnlyList<ClosedTrade> history, long us)
    {
        var d = TradingDay(us); var s = 0.0;
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var h = history[i];
            if (TradingDay(h.ExitUs) == d) s += h.Pnl;
            else if (h.ExitUs < us && TradingDay(h.ExitUs) < d) break;
        }
        return s;
    }

    private static double? AnnualSharpe(IReadOnlyList<ClosedTrade> history, double startBalance)
    {
        if (history.Count == 0) return null;
        var pnl = new Dictionary<long, double>();
        foreach (var h in history) { var d = TradingDay(h.ExitUs); pnl[d] = pnl.GetValueOrDefault(d) + h.Pnl; }
        var first = TradingDay(history[0].EntryUs);
        var last = pnl.Keys.Max();
        var returns = new List<double>();
        var balance = startBalance;
        for (var d = first; d <= last; d++)
        {
            var weekday = ((d + 4) % 7 + 7) % 7; // dzień 0 = czw 1970-01-01; 0 = niedziela, 6 = sobota
            var p = pnl.GetValueOrDefault(d);
            if ((weekday == 0 || weekday == 6) && p == 0) continue;
            returns.Add(p / balance);
            balance += p;
        }
        var n = returns.Count;
        if (n < 2) return null;
        var mean = returns.Average();
        var sd = Math.Sqrt(returns.Sum(x => (x - mean) * (x - mean)) / (n - 1));
        return sd > 0 ? mean / sd * Math.Sqrt(252) : null;
    }
}
