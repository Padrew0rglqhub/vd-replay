using System.Globalization;
using Parquet;
using Parquet.Schema;

namespace VdReplay.Core.Depth;

/// <summary>
/// Odczyt pliku księgi (format apki = format nagrywarki, docs/DEPTH-FORMAT.md): parquet z kolumnami
/// <c>ts</c> (czas UTC), <c>strona</c>/<c>side</c> (B/A), <c>cena</c>/<c>price</c>, <c>rozmiar</c>/<c>size</c>, opcjonalnie <c>zlecen</c>/<c>orders</c>.
/// Typy liczbowe dowolne (float/double/int/long/short), czas jako timestamp albo int64 (ns/µs/ms/s rozpoznawane po wielkości).
/// Wiersze nie muszą być posortowane — migawki są grupowane po czasie, a poziomy w migawce układane (bidy malejąco, aski rosnąco).
/// </summary>
public static class DepthReader
{
    public static readonly string[] TimeNames = ["ts", "time", "czas", "timestamp"];
    public static readonly string[] SideNames = ["strona", "side"];
    public static readonly string[] PriceNames = ["cena", "price"];
    public static readonly string[] SizeNames = ["rozmiar", "size"];
    public static readonly string[] OrdersNames = ["zlecen", "orders"];
    private static readonly long EpochTicks = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    /// <summary>Plik luk obok pliku dnia: <c>YYYY-MM-DD-przerwy.txt</c> albo <c>YYYY-MM-DD-gaps.txt</c>.</summary>
    public static string? GapsFile(string dayPath)
    {
        var dir = Path.GetDirectoryName(dayPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(dayPath);
        foreach (var suf in new[] { "-przerwy.txt", "-gaps.txt" })
        {
            var p = Path.Combine(dir, stem + suf);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// Luki: linie „od -&gt; do” (ISO 8601; bez strefy = UTC; # = komentarz). Czas zapisany bez ułamka sekundy w „do” obejmuje całą tę sekundę
    /// (nagrywarka zapisuje pełne sekundy, a „17:21:16 -&gt; 17:21:16” to luka w tej sekundzie).
    /// </summary>
    public static List<(long From, long To)> ParseGaps(IEnumerable<string> lines)
    {
        var res = new List<(long, long)>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split("->", 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !TryTime(parts[0], out var f, out _) || !TryTime(parts[1], out var t, out var whole)) continue;
            if (whole) t += 999_999;
            if (t >= f) res.Add((f, t));
        }
        return res;
    }

    private static bool TryTime(string s, out long us, out bool wholeSecond)
    {
        us = 0; wholeSecond = false;
        if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)) return false;
        us = (d.UtcTicks - EpochTicks) / 10;
        wholeSecond = !s.Contains('.') && !s.Contains(',');   // zapis bez ułamka sekundy (jak w nagrywarce)
        return true;
    }

    public static DepthDay Read(string path, string symbol, DateOnly day)
    {
        using var fs = File.OpenRead(path);
        var reader = ParquetReader.CreateAsync(fs).GetAwaiter().GetResult();
        long[] t; byte[] ask; float[] price; int[] size; short[] orders;
        try
        {
            var fields = reader.Schema.GetDataFields();
            var fT = Find(fields, TimeNames, true)!; var fS = Find(fields, SideNames, true)!;
            var fP = Find(fields, PriceNames, true)!; var fZ = Find(fields, SizeNames, true)!;
            var fO = Find(fields, OrdersNames, false);
            long total = 0;
            for (var g = 0; g < reader.RowGroupCount; g++) total += reader.RowGroups[g].RowCount;
            var n = checked((int)total);
            t = new long[n]; ask = new byte[n]; price = new float[n]; size = new int[n]; orders = new short[n];
            var o = 0;
            for (var g = 0; g < reader.RowGroupCount; g++)
            {
                using var rg = reader.OpenRowGroupReader(g);
                var m = checked((int)rg.RowCount);
                ReadTimes(rg, fT, m, t.AsSpan(o, m));
                ReadSides(rg, fS, m, ask.AsSpan(o, m));
                var d = ReadNum(rg, fP, m); for (var i = 0; i < m; i++) price[o + i] = (float)d[i];
                d = ReadNum(rg, fZ, m); for (var i = 0; i < m; i++) size[o + i] = (int)Math.Clamp(d[i], 0, int.MaxValue);
                if (fO is not null) { d = ReadNum(rg, fO, m); for (var i = 0; i < m; i++) orders[o + i] = (short)Math.Clamp(d[i], 0, short.MaxValue); }
                o += m;
            }
        }
        finally { reader.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        var gapsPath = GapsFile(path);
        var gaps = gapsPath is null ? [] : ParseGaps(File.ReadLines(gapsPath));
        return Build(symbol, day, t, ask, price, size, orders, gaps);
    }

    /// <summary>Składa dzień z wierszy (dowolna kolejność): grupowanie po czasie, w migawce bidy malejąco, aski rosnąco, puste rozmiary pomijane.</summary>
    public static DepthDay Build(string symbol, DateOnly day, long[] t, byte[] ask, float[] price, int[] size, short[] orders, IEnumerable<(long, long)> gaps)
    {
        var n = t.Length;
        var idx = new int[n];
        for (var i = 0; i < n; i++) idx[i] = i;
        var sorted = true;
        for (var i = 1; i < n && sorted; i++) if (t[i] < t[i - 1]) sorted = false;
        if (!sorted) { var keys = (long[])t.Clone(); Array.Sort(keys, idx); }

        var times = new List<long>(n / 30 + 1); var start = new List<int>(n / 30 + 2); var askStart = new List<int>(n / 30 + 1);
        var oP = new float[n]; var oS = new int[n]; var oO = new short[n];
        var w = 0; var bids = new List<int>(64); var asks = new List<int>(64);
        for (var i = 0; i < n;)
        {
            var ts = t[idx[i]];
            bids.Clear(); asks.Clear();
            while (i < n && t[idx[i]] == ts)
            {
                var r = idx[i++];
                if (size[r] <= 0 || !float.IsFinite(price[r])) continue;
                (ask[r] == 1 ? asks : bids).Add(r);
            }
            bids.Sort((a, b) => price[b].CompareTo(price[a]));
            asks.Sort((a, b) => price[a].CompareTo(price[b]));
            times.Add(ts); start.Add(w);
            foreach (var r in bids) { oP[w] = price[r]; oS[w] = size[r]; oO[w] = orders[r]; w++; }
            askStart.Add(w);
            foreach (var r in asks) { oP[w] = price[r]; oS[w] = size[r]; oO[w] = orders[r]; w++; }
        }
        start.Add(w);
        if (w < n) { Array.Resize(ref oP, w); Array.Resize(ref oS, w); Array.Resize(ref oO, w); }
        return new DepthDay(symbol, day, [.. times], [.. start], [.. askStart], oP, oS, oO, [.. gaps]);
    }

    private static DataField? Find(DataField[] fields, string[] names, bool required)
    {
        foreach (var nm in names)
            if (fields.FirstOrDefault(f => string.Equals(f.Name, nm, StringComparison.OrdinalIgnoreCase)) is { } f) return f;
        return required ? throw new InvalidDataException($"Depth file: missing column '{string.Join("' / '", names)}'") : null;
    }

    private static T[] Vals<T>(ParquetRowGroupReader rg, DataField f, int n) where T : struct
    {
        if (f.IsNullable)
        {
            var b = new T?[n];
            rg.ReadAsync<T>(f, b.AsMemory()).GetAwaiter().GetResult();
            var r = new T[n];
            for (var i = 0; i < n; i++) r[i] = b[i] ?? default;
            return r;
        }
        var a = new T[n];
        rg.ReadAsync<T>(f, a.AsMemory()).GetAwaiter().GetResult();
        return a;
    }

    private static double[] ReadNum(ParquetRowGroupReader rg, DataField f, int n)
    {
        var ct = f.ClrType;
        if (ct == typeof(double)) return Vals<double>(rg, f, n);
        if (ct == typeof(float)) return [.. Vals<float>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(int)) return [.. Vals<int>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(long)) return [.. Vals<long>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(short)) return [.. Vals<short>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(byte)) return [.. Vals<byte>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(sbyte)) return [.. Vals<sbyte>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(uint)) return [.. Vals<uint>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(ushort)) return [.. Vals<ushort>(rg, f, n).Select(v => (double)v)];
        if (ct == typeof(decimal)) return [.. Vals<decimal>(rg, f, n).Select(v => (double)v)];
        throw new InvalidDataException($"Depth file: column '{f.Name}' has unsupported type {ct.Name}");
    }

    private static void ReadTimes(ParquetRowGroupReader rg, DataField f, int n, Span<long> dst)
    {
        var ct = f.ClrType;
        if (ct == typeof(DateTime)) { var v = Vals<DateTime>(rg, f, n); for (var i = 0; i < n; i++) dst[i] = (v[i].Ticks - EpochTicks) / 10; return; }
        if (ct == typeof(DateTimeOffset)) { var v = Vals<DateTimeOffset>(rg, f, n); for (var i = 0; i < n; i++) dst[i] = (v[i].UtcTicks - EpochTicks) / 10; return; }
        if (ct == typeof(long))
        {
            var v = Vals<long>(rg, f, n);
            for (var i = 0; i < n; i++) dst[i] = EpochToUs(v[i]);
            return;
        }
        throw new InvalidDataException($"Depth file: time column '{f.Name}' must be a timestamp or int64, not {ct.Name}");
    }

    /// <summary>Liczba od epoki → µs: ns (&gt; 1e17), µs (&gt; 1e14), ms (&gt; 1e11), inaczej sekundy.</summary>
    public static long EpochToUs(long v) => v > 100_000_000_000_000_000L ? v / 1000 : v > 100_000_000_000_000L ? v : v > 100_000_000_000L ? v * 1000 : v * 1_000_000;

    private static void ReadSides(ParquetRowGroupReader rg, DataField f, int n, Span<byte> dst)
    {
        if (f.ClrType == typeof(string) || f.ClrType == typeof(ReadOnlyMemory<char>))
        {
            var v = new string?[n];
            rg.ReadAsync(f, v.AsMemory()).GetAwaiter().GetResult();
            string? last = null; byte lastB = 0;
            for (var i = 0; i < n; i++)
            {
                var s = v[i];
                if (!ReferenceEquals(s, last)) { last = s; lastB = SideOf(s); }
                dst[i] = lastB;
            }
            return;
        }
        if (f.ClrType == typeof(bool)) { var b = Vals<bool>(rg, f, n); for (var i = 0; i < n; i++) dst[i] = b[i] ? (byte)1 : (byte)0; return; }
        var d = ReadNum(rg, f, n);
        for (var i = 0; i < n; i++) dst[i] = d[i] >= 1 ? (byte)1 : (byte)0;
    }

    /// <summary>Strona z tekstu: A / Ask / S / Sell / Offer = ask (1); B / Bid / Buy = bid (0); inne = bid.</summary>
    public static byte SideOf(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        var c = char.ToUpperInvariant(s.TrimStart()[0]);
        return c is 'A' or 'S' or 'O' ? (byte)1 : (byte)0;
    }
}
