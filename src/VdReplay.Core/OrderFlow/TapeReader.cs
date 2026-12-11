using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.OrderFlow;

/// <summary>Wiersz taśmy: transakcje sklejone (ta sama cena, ten sam agresor, w oknie 1 ms od pierwszej); Ticks = ile surowych transakcji w wierszu.</summary>
public readonly record struct TapeRow(long TimeUs, double Price, long Size, byte Aggressor, int Ticks);

/// <summary>Taśma jednej świecy: wiersze chronologicznie (najwyżej <see cref="TapeReader.MaxRows"/> najnowszych) i sumy z CAŁEGO zakresu.</summary>
public sealed class TapeResult
{
    public TapeRow[] Rows = [];
    public int Count;            // wszystkie wiersze (po sklejeniu), także nieprzechowane
    public long TotalSize;       // suma Size = wolumen świecy
    public int TotalTicks;       // suma surowych transakcji
    public bool Truncated => Rows.Length < Count;
}

/// <summary>
/// Taśma transakcji świecy z surowych ticków (dzień po dniu; wczytanie w tle). Replay: tylko ticki &lt;= T (kursor), nic z przyszłości.
/// Okno świecy [start, end) w sekundach UTC.
/// </summary>
public sealed class TapeReader(FootprintStore store)
{
    public const int MaxRows = 5000;
    private const long AggregateUs = 1000;

    public FootprintStore Store => store;

    public TapeResult? Get(long startSec, long endSec, ReplayEngine? engine, out bool pending)
    {
        pending = false;
        var res = new List<TapeRow>(256);
        long total = 0; var ticks = 0; var count = 0;
        var lo = startSec * 1_000_000L; var hi = endSec * 1_000_000L;
        if (engine is not null) hi = Math.Min(hi, engine.CursorUs + 1);   // ticki <= T
        var days = 0;
        for (var dayStart = M1Builder.FloorDiv(startSec, 86400) * 86400; dayStart < endSec; dayStart += 86400)
        {
            var day = ReplayEngine.UtcDay(dayStart * 1_000_000L);
            if (!store.HasDay(day)) continue;
            if (!store.TryGetTicks(day, out var td)) { store.PrefetchTicks(day); pending = true; continue; }
            days++;
            int a = 0, b = td.Count;
            while (a < b) { var m = (a + b) >>> 1; if (td.TimeUs[m] < lo) a = m + 1; else b = m; }
            TapeRow cur = default; var open = false;
            for (var i = a; i < td.Count && td.TimeUs[i] < hi; i++)
            {
                var t = td.TimeUs[i]; var size = td.Volume[i]; var ag = td.Aggressor[i];
                total += size; ticks++;
                if (open && td.Price[i] == cur.Price && ag == cur.Aggressor && t - cur.TimeUs <= AggregateUs) { cur = cur with { Size = cur.Size + size, Ticks = cur.Ticks + 1 }; continue; }
                if (open) { Push(res, cur); count++; }
                cur = new TapeRow(t, td.Price[i], size, ag, 1); open = true;
            }
            if (open) { Push(res, cur); count++; }
        }
        if (pending) return null;
        if (days == 0) return null;
        return new TapeResult { Rows = res.ToArray(), Count = count, TotalSize = total, TotalTicks = ticks };
    }

    private static void Push(List<TapeRow> rows, TapeRow r)
    {
        if (rows.Count >= MaxRows) rows.RemoveRange(0, rows.Count / 2);   // zostają najnowsze
        rows.Add(r);
    }
}
