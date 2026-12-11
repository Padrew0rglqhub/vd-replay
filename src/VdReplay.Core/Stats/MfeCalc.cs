using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Stats;

/// <summary>
/// MFE (maximum favorable excursion): największy ruch ceny na korzyść pozycji od wejścia do wyjścia, z ticków z czasu trwania trade'u
/// (ticki o czasie w [wejście, wyjście]). Wynik w punktach ceny, ≥ 0 (trade, który ani razu nie był na plusie, ma 0).
/// Liczone raz na trade i zapisywane w &lt;sesja&gt;/mfe.json (klucz = tradeId).
/// </summary>
public static class MfeCalc
{
    public const string FileName = "mfe.json";

    /// <summary>MFE z ticków dni UTC pokrywających trade; <paramref name="day"/> zwraca ticki dnia („yyyy-MM-dd” UTC) albo null (brak danych). Null = żadnego ticka w czasie trade'u.</summary>
    public static double? Points(Func<string, TickDay?> day, long entryUs, long exitUs, int side, double entry)
    {
        if (exitUs < entryUs) return null;
        double? best = null;
        var d0 = DateOnly.FromDateTime(Charting.MarketTime.Epoch.AddTicks(entryUs * 10));
        var d1 = DateOnly.FromDateTime(Charting.MarketTime.Epoch.AddTicks(exitUs * 10));
        for (var d = d0; d <= d1; d = d.AddDays(1))
        {
            var td = day(d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            if (td is null) continue;
            var m = Points(td, entryUs, exitUs, side, entry);
            if (m is { } v) best = Math.Max(best ?? 0, v);
        }
        return best;
    }

    /// <summary>MFE z ticków jednego dnia (posortowanych po czasie); null = brak ticków w przedziale.</summary>
    public static double? Points(TickDay t, long entryUs, long exitUs, int side, double entry)
    {
        var i = LowerBound(t.TimeUs, t.Count, entryUs);
        double? best = null;
        for (; i < t.Count && t.TimeUs[i] <= exitUs; i++)
        {
            var fav = (t.Price[i] - entry) * (side >= 0 ? 1 : -1);
            best = Math.Max(best ?? 0, Math.Max(0, fav));
        }
        return best;
    }

    /// <summary>Liczba ticków w [from, to) (posortowane czasy).</summary>
    public static long CountTicks(TickDay t, long fromUs, long toUs) =>
        toUs <= fromUs ? 0 : Math.Max(0, LowerBound(t.TimeUs, t.Count, toUs) - LowerBound(t.TimeUs, t.Count, fromUs));

    public static int LowerBound(long[] a, int n, long v)
    {
        int lo = 0, hi = n;
        while (lo < hi) { var mid = (lo + hi) >>> 1; if (a[mid] < v) lo = mid + 1; else hi = mid; }
        return lo;
    }

    public static Dictionary<string, double> Load(string sessionDir)
    {
        try
        {
            var p = Path.Combine(sessionDir, FileName);
            if (!File.Exists(p)) return [];
            return JsonSerializer.Deserialize<MfeFile>(File.ReadAllText(p))?.Points ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return []; }
    }

    public static void Save(string sessionDir, Dictionary<string, double> points)
    {
        var p = Path.Combine(sessionDir, FileName);
        var tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new MfeFile { Points = points }, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, p, overwrite: true);
    }

    /// <summary>
    /// Dolicza brakujące MFE trade'ów sesji z archiwum ticków (dni ładowane raz, po kolei) i zapisuje mfe.json; zwraca liczbę nowych wpisów.
    /// Trade bez ticków (brak danych w archiwum) dostaje wpis dopiero, gdy dane się pojawią.
    /// </summary>
    public static int Fill(string sessionDir, IReadOnlyList<StatTrade> trades, Func<string, string, TickDay?> tickDay, CancellationToken ct = default)
    {
        var have = Load(sessionDir);
        var added = 0;
        foreach (var t in trades.Where(t => !have.ContainsKey(t.Id)).OrderBy(t => t.EntryUs))
        {
            if (ct.IsCancellationRequested) break;
            var m = Points(day => tickDay(t.Symbol, day), t.EntryUs, t.ExitUs, t.Side, t.Entry);
            if (m is null) continue;
            have[t.Id] = Math.Round(m.Value, 6); added++;
        }
        if (added > 0) Save(sessionDir, have);
        return added;
    }

    private sealed class MfeFile
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, double> Points { get; set; } = [];
    }
}

/// <summary>Ticki z archiwum dla liczenia MFE (bez replaya): najwyżej kilka dni w pamięci na symbol.</summary>
public sealed class ArchiveTicks(string archiveRoot)
{
    private readonly Dictionary<string, TickDayStore> _stores = [];

    public TickDay? Day(string symbol, string day)
    {
        try
        {
            var inst = Instrument.All.FirstOrDefault(i => i.UiName == symbol);
            if (inst is null) return null;
            if (!_stores.TryGetValue(symbol, out var s)) _stores[symbol] = s = new TickDayStore(archiveRoot, inst);
            if (!s.Days.Contains(day)) return null;
            return s.Load(day);
        }
        catch (Exception) { return null; }   // uszkodzony albo niedostępny plik ticków = brak MFE dla tego dnia
    }
}
