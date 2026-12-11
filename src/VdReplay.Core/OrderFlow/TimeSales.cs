using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Ustawienia panelu Time &amp; Sales (spec 05 §21.2): sklejanie (czas od PIERWSZEJ transakcji wiersza ≤ <see cref="DelayMs"/>, ta sama cena,
/// ten sam agresor — każde kryterium można wyłączyć), filtr minimalnej wielkości (po sklejeniu), próg dużej wielkości (kolor), limit wierszy.
/// </summary>
public sealed record TimeSalesOptions
{
    public bool Aggregate { get; init; } = true;
    public bool ByTime { get; init; } = true;
    public int DelayMs { get; init; } = 1;
    public bool ByPrice { get; init; } = true;
    public bool ByAggressor { get; init; } = true;
    public long MinSize { get; init; }
    public long BigSize { get; init; } = 20;
    public int RowsLimit { get; init; } = 100;
}

/// <summary>Taśma transakcji do czasu replaya: najnowsze na górze, nic z przyszłości (ticki &lt;= kursor).</summary>
public static class TimeSales
{
    /// <summary>
    /// Sklejenie ticków [from, to) dnia chronologicznie. Wiersz zachowuje czas, cenę i agresora pierwszej transakcji, rośnie tylko Size;
    /// tick bez agresora nie skleja się (wiersz musi mieć agresora, §21.4).
    /// </summary>
    public static List<TapeRow> AggregateRange(TickDay td, int from, int to, TimeSalesOptions o)
    {
        var res = new List<TapeRow>(Math.Max(0, to - from));
        var delayUs = (long)o.DelayMs * 1000;
        TapeRow cur = default; var open = false;
        for (var i = from; i < to; i++)
        {
            var t = td.TimeUs[i]; var p = td.Price[i]; var ag = td.Aggressor[i]; var size = td.Volume[i];
            if (open && o.Aggregate && Joins(cur, t, p, ag, delayUs, o)) { cur = cur with { Size = cur.Size + size, Ticks = cur.Ticks + 1 }; continue; }
            if (open) res.Add(cur);
            cur = new TapeRow(t, p, size, ag, 1); open = true;
        }
        if (open) res.Add(cur);
        return res;
    }

    private static bool Joins(TapeRow row, long t, double p, byte ag, long delayUs, TimeSalesOptions o) =>
        row.Aggressor != 0 && ag != 0
        && (!o.ByTime || t - row.TimeUs <= delayUs)
        && (!o.ByPrice || p == row.Price)
        && (!o.ByAggressor || ag == row.Aggressor);

    /// <summary>Indeks pierwszego ticku o czasie &gt; <paramref name="us"/> (ticki posortowane).</summary>
    public static int UpperBound(TickDay td, long us)
    {
        int a = 0, b = td.Count;
        while (a < b) { var m = (a + b) >>> 1; if (td.TimeUs[m] <= us) a = m + 1; else b = m; }
        return a;
    }

    /// <summary>
    /// Najnowsze wiersze (najnowszy pierwszy) do <paramref name="cursorUs"/> włącznie, po sklejeniu i filtrze Size, najwyżej <see cref="TimeSalesOptions.RowsLimit"/>.
    /// <paramref name="days"/> — dni ticków od najnowszego (bieżący dzień, potem poprzednie). Liczy tylko okno z końca dnia, poszerzane, gdy filtr odsiał za dużo.
    /// </summary>
    public static List<TapeRow> Latest(IReadOnlyList<TickDay> days, long cursorUs, TimeSalesOptions o)
    {
        var limit = Math.Max(1, o.RowsLimit);
        var outRows = new List<TapeRow>(limit);
        foreach (var td in days)
        {
            var hi = UpperBound(td, cursorUs);
            if (hi == 0) continue;
            var window = Math.Max(limit * 8, 2048);
            List<TapeRow> rows;
            while (true)
            {
                var lo = Math.Max(0, hi - window);
                // początek okna nie tnie sklejonego wiersza: cofamy się po tickach, które mogłyby dokleić się do poprzedniego
                while (lo > 0 && o.Aggregate && td.TimeUs[lo] - td.TimeUs[lo - 1] <= (long)o.DelayMs * 1000) lo--;
                rows = AggregateRange(td, lo, hi, o);
                var kept = 0;
                foreach (var r in rows) if (r.Size >= o.MinSize) kept++;
                if (lo == 0 || kept >= limit - outRows.Count) break;
                window *= 4;
            }
            for (var i = rows.Count - 1; i >= 0 && outRows.Count < limit; i--)
                if (rows[i].Size >= o.MinSize) outRows.Add(rows[i]);
            if (outRows.Count >= limit) break;
        }
        return outRows;
    }
}
