using VdReplay.Core.Charting;

namespace VdReplay.Core.Trading;

/// <summary>Grupa trade'ów w rozkładzie (strona, sesja, godzina wejścia): liczba, wygrane, suma $, suma R (tylko trade'y z R).</summary>
public sealed record PerfGroup(string Name, int Trades, int Wins, double Pnl, double TotalR)
{
    public double WinRate => Trades > 0 ? (double)Wins / Trades : 0;
}

/// <summary>
/// Account performance sesji SIM (spec 05 §15 w wersji symulatora): statystyki <see cref="SimStats"/> (te same co trades.json z e6b),
/// najlepszy i najgorszy trade oraz rozkład po stronie, po sesji (lista sesji z ustawień wykresu — sesja trwa do otwarcia następnej) i po godzinie wejścia (PL).
/// </summary>
public sealed record PerformanceReport(SimStats Stats, double? Best, double? Worst, IReadOnlyList<PerfGroup> BySide, IReadOnlyList<PerfGroup> BySession, IReadOnlyList<PerfGroup> ByHour)
{
    public static PerformanceReport Of(IReadOnlyList<ClosedTrade> history, double startBalance, IReadOnlyList<SessionDef> sessions, long startUs = 0)
    {
        var stats = SimStats.Of(history, startBalance, startUs);
        double? best = history.Count > 0 ? history.Max(h => h.Pnl) : null;
        double? worst = history.Count > 0 ? history.Min(h => h.Pnl) : null;
        var side = Group(history, h => h.Side > 0 ? "Long" : "Short");
        var bySide = new[] { "Long", "Short" }.Select(n => side.GetValueOrDefault(n) ?? new PerfGroup(n, 0, 0, 0, 0)).ToList();
        var sess = Group(history, h => SessionName(h.EntryUs, sessions));
        var order = sessions.Where(s => s.Enabled).Select(s => s.Name).Distinct().ToList();
        var bySession = sess.Values.OrderBy(g => order.IndexOf(g.Name) is var i && i < 0 ? int.MaxValue : i).ToList();
        var byHour = Group(history, h => HourPl(h.EntryUs).ToString("00", System.Globalization.CultureInfo.InvariantCulture)).Values.OrderBy(g => g.Name, StringComparer.Ordinal).ToList();
        return new PerformanceReport(stats, best, worst, bySide, bySession, byHour);
    }

    /// <summary>Sesja wejścia: ostatnie otwarcie włączonej sesji ≤ czas wejścia; brak sesji = „—”.</summary>
    public static string SessionName(long us, IReadOnlyList<SessionDef> sessions)
    {
        var (_, k) = TimeSeparators.LastSessionOpen(Math.DivRem(us, 1_000_000L, out var rem) - (rem < 0 ? 1 : 0), sessions);
        return k < 0 ? "—" : sessions[k].Name;
    }

    /// <summary>Godzina wejścia w czasie polskim (0–23).</summary>
    public static int HourPl(long us)
    {
        var utc = MarketTime.Epoch.AddTicks(us * 10);
        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), MarketTime.Display).Hour;
    }

    private static Dictionary<string, PerfGroup> Group(IReadOnlyList<ClosedTrade> history, Func<ClosedTrade, string> key)
    {
        var d = new Dictionary<string, PerfGroup>();
        foreach (var h in history)
        {
            var k = key(h);
            var g = d.GetValueOrDefault(k) ?? new PerfGroup(k, 0, 0, 0, 0);
            d[k] = g with { Trades = g.Trades + 1, Wins = g.Wins + (h.Pnl > 0 ? 1 : 0), Pnl = g.Pnl + h.Pnl, TotalR = g.TotalR + (h.R ?? 0) };
        }
        return d;
    }
}
