using Parquet;
using Parquet.Data;
using Parquet.Schema;

namespace VdReplay.Core.Data;

/// <summary>Czytanie plików parquet (ticki dnia, legacy M1) przez Parquet.Net — jedna grupa wierszy naraz.</summary>
public static class ParquetReaders
{
    private static readonly DateTime Epoch = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static TickDay ReadTicks(string path)
    {
        using var fs = File.OpenRead(path);
        var reader = ParquetReader.CreateAsync(fs).GetAwaiter().GetResult();
        try
        {
            var fields = reader.Schema.GetDataFields();
            var fTime = Find(fields, "czas"); var fPrice = Find(fields, "cena");
            var fVol = Find(fields, "wolumen"); var fAgr = fields.FirstOrDefault(f => f.Name == "agresor");

            var total = 0;
            for (var g = 0; g < reader.RowGroupCount; g++) total += checked((int)reader.RowGroups[g].RowCount);
            var t = new long[total]; var p = new double[total]; var v = new long[total]; var a = new byte[total];
            var o = 0;
            for (var g = 0; g < reader.RowGroupCount; g++)
            {
                using var rg = reader.OpenRowGroupReader(g);
                var n = checked((int)rg.RowCount);
                var ct = Read(rg, fTime, n, ref _bufTime);
                var cp = Read(rg, fPrice, n, ref _bufPrice);
                var cv = Read(rg, fVol, n, ref _bufVol);
                string?[]? ca = null;
                if (fAgr is not null)
                {
                    if (_bufAggr is null || _bufAggr.Length < n) _bufAggr = new string?[n];
                    ca = _bufAggr;
                    rg.ReadAsync(fAgr, ca.AsMemory(0, n)).GetAwaiter().GetResult();
                }
                for (var i = 0; i < n; i++)
                {
                    t[o + i] = ToUs(ct[i]!.Value);
                    p[o + i] = cp[i] ?? double.NaN;
                    v[o + i] = cv[i] ?? 0;
                    a[o + i] = ca is null ? (byte)0 : TickDay.MapAggressor(ca[i]);
                }
                o += n;
            }
            return new TickDay(t, p, v, a, o);
        }
        finally { reader.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    /// <summary>
    /// Legacy M1 (pandas, naiwny indeks UTC w kolumnie ts). Zwraca tylko minuty o czasie &lt; <paramref name="before"/>.
    /// Kolumny czytane po jednej do wspólnego bufora (szczyt RAM = jedna grupa wierszy × jedna kolumna + tablica rekordów).
    /// </summary>
    public static List<M1Bar> ReadLegacyM1(string path, long before)
    {
        var res = new List<M1Bar>();
        using var fs = File.OpenRead(path);
        var reader = ParquetReader.CreateAsync(fs).GetAwaiter().GetResult();
        try
        {
            var fields = reader.Schema.GetDataFields();
            var fTs = fields.First(f => f.ClrType == typeof(DateTime));
            var fO = Find(fields, "open"); var fH = Find(fields, "high"); var fL = Find(fields, "low");
            var fC = Find(fields, "close"); var fV = Find(fields, "volume");
            DateTime?[]? bufT = null; double?[]? bufD = null; long?[]? bufV = null;
            for (var g = 0; g < reader.RowGroupCount; g++)
            {
                using var rg = reader.OpenRowGroupReader(g);
                var n = checked((int)rg.RowCount);
                var bars = new M1Bar[n];
                var ts = Read(rg, fTs, n, ref bufT);
                for (var i = 0; i < n; i++) bars[i].Time = ToUs(ts[i]!.Value) / 1_000_000L;
                var d = Read(rg, fO, n, ref bufD); for (var i = 0; i < n; i++) bars[i].Open = d[i] ?? double.NaN;
                d = Read(rg, fH, n, ref bufD); for (var i = 0; i < n; i++) bars[i].High = d[i] ?? double.NaN;
                d = Read(rg, fL, n, ref bufD); for (var i = 0; i < n; i++) bars[i].Low = d[i] ?? double.NaN;
                d = Read(rg, fC, n, ref bufD); for (var i = 0; i < n; i++) bars[i].Close = d[i] ?? double.NaN;
                var v = Read(rg, fV, n, ref bufV); for (var i = 0; i < n; i++) bars[i].Volume = checked((int)(v[i] ?? 0));
                foreach (var b in bars) if (b.Time < before) res.Add(b);
            }
        }
        finally { reader.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        res.Sort((x, y) => x.Time.CompareTo(y.Time));
        return res;
    }

    // Bufory kolumn współdzielone między dniami (jeden wątek budowy) — bez tego każdy dzień zostawia ~150 MB śmieci na LOH.
    [ThreadStatic] private static DateTime?[]? _bufTime;
    [ThreadStatic] private static double?[]? _bufPrice;
    [ThreadStatic] private static long?[]? _bufVol;
    [ThreadStatic] private static string?[]? _bufAggr;

    /// <summary>Zwalnia bufory kolumn tego wątku (po zakończeniu budowy — inaczej trzymałyby ~150 MB).</summary>
    public static void ReleaseBuffers() { _bufTime = null; _bufPrice = null; _bufVol = null; _bufAggr = null; }

    private static T?[] Read<T>(ParquetRowGroupReader rg, DataField f, int n, ref T?[]? buf) where T : struct
    {
        if (buf is null || buf.Length < n) buf = new T?[n];
        rg.ReadAsync(f, buf.AsMemory(0, n)).GetAwaiter().GetResult();
        return buf;
    }

    private static DataField Find(DataField[] fields, string name) =>
        fields.FirstOrDefault(f => f.Name == name) ?? throw new InvalidDataException($"brak kolumny '{name}'");

    private static long ToUs(DateTime dt) => (dt.Ticks - Epoch.Ticks) / 10;
}
