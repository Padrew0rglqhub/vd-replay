using Parquet;
using Parquet.Data;
using Parquet.Schema;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vdr-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

internal static class TestParquet
{
    /// <summary>Zapisuje plik ticków dnia w schemacie archiwum (czas UTC, cena, wolumen, agresor, printow — kolumny opcjonalne).</summary>
    public static void WriteTicks(string path, IReadOnlyList<(DateTime utc, double price, long vol, string aggr)> ticks)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var fT = new DataField<DateTime?>("czas"); var fP = new DataField<double?>("cena");
        var fV = new DataField<long?>("wolumen"); var fA = new DataField<string?>("agresor"); var fN = new DataField<long?>("printow");
        using var fs = File.Create(path);
        var w = ParquetWriter.CreateAsync(new ParquetSchema(fT, fP, fV, fA, fN), fs).GetAwaiter().GetResult();
        using (var rg = w.CreateRowGroup())
        {
            rg.WriteAsync<DateTime>(fT, new ReadOnlyMemory<DateTime?>(ticks.Select(t => (DateTime?)DateTime.SpecifyKind(t.utc, DateTimeKind.Utc)).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync<double>(fP, new ReadOnlyMemory<double?>(ticks.Select(t => (double?)t.price).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync<long>(fV, new ReadOnlyMemory<long?>(ticks.Select(t => (long?)t.vol).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync(fA, ticks.Select(t => t.aggr).ToArray()).GetAwaiter().GetResult();
            rg.WriteAsync<long>(fN, new ReadOnlyMemory<long?>(ticks.Select(_ => (long?)1).ToArray())).GetAwaiter().GetResult();
        }
        w.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public static void WriteLegacy(string path, IReadOnlyList<(DateTime naiveUtc, double c, long v)> bars)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var fO = new DataField<double?>("open"); var fH = new DataField<double?>("high"); var fL = new DataField<double?>("low");
        var fC = new DataField<double?>("close"); var fV = new DataField<long?>("volume"); var fT = new DataField<DateTime?>("ts");
        using var fs = File.Create(path);
        var w = ParquetWriter.CreateAsync(new ParquetSchema(fO, fH, fL, fC, fV, fT), fs).GetAwaiter().GetResult();
        using (var rg = w.CreateRowGroup())
        {
            rg.WriteAsync<double>(fO, new ReadOnlyMemory<double?>(bars.Select(b => (double?)b.c).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync<double>(fH, new ReadOnlyMemory<double?>(bars.Select(b => (double?)(b.c + 1)).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync<double>(fL, new ReadOnlyMemory<double?>(bars.Select(b => (double?)(b.c - 1)).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync<double>(fC, new ReadOnlyMemory<double?>(bars.Select(b => (double?)b.c).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync<long>(fV, new ReadOnlyMemory<long?>(bars.Select(b => (long?)b.v).ToArray())).GetAwaiter().GetResult();
            rg.WriteAsync<DateTime>(fT, new ReadOnlyMemory<DateTime?>(bars.Select(b => (DateTime?)DateTime.SpecifyKind(b.naiveUtc, DateTimeKind.Unspecified)).ToArray())).GetAwaiter().GetResult();
        }
        w.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

public class M1CacheTests
{
    [Fact]
    public void WriteRead_RoundTrips_Records()
    {
        using var t = new TempDir();
        var path = M1Cache.BinPath(t.Path, "MNQ");
        var bars = Enumerable.Range(0, 1000).Select(i => new M1Bar
        {
            Time = 1_700_000_000L + i * 60, Open = i, High = i + 1.25, Low = i - 1.25, Close = i + 0.5,
            Volume = i * 3, Buy = i, Sell = i * 2, DMax = i, DMin = -i,
        }).ToArray();
        M1Cache.Write(path, bars);
        Assert.Equal(32 + 1000 * 60, new FileInfo(path).Length);
        var back = M1Cache.Read(path)!;
        Assert.Equal(bars.Length, back.Length);
        Assert.Equal(bars[777], back[777]);
    }

    [Fact]
    public void Append_Extends_File_Without_Rewriting_And_Info_Matches()
    {
        using var t = new TempDir();
        var path = M1Cache.BinPath(t.Path, "ES");
        M1Cache.Write(path, [new M1Bar { Time = 60, Open = 1 }, new M1Bar { Time = 120, Open = 2 }]);
        M1Cache.Append(path, [new M1Bar { Time = 180, Open = 3 }, new M1Bar { Time = 240, Open = 4 }]);
        var info = M1Cache.ReadInfo(path)!.Value;
        Assert.Equal((4L, 60L, 240L), (info.Count, info.FirstTime, info.LastTime));
        var back = M1Cache.Read(path)!;
        Assert.Equal([1.0, 2.0, 3.0, 4.0], back.Select(b => b.Open).ToArray());
        // plik uszkodzony (urwany po dopisaniu rekordów, przed nagłówkiem) jest nieprawidłowy, nie „po cichu zły”
        File.AppendAllText(path, "x");
        Assert.Null(M1Cache.ReadInfo(path));
        Assert.Null(M1Cache.Read(path));
    }

    [Fact]
    public void Read_Missing_Truncated_Or_Garbage_ReturnsNull()
    {
        using var t = new TempDir();
        var path = M1Cache.BinPath(t.Path, "ES");
        Assert.Null(M1Cache.Read(path));
        M1Cache.Write(path, [new M1Bar { Time = 60 }, new M1Bar { Time = 120 }]);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..^7]);
        Assert.Null(M1Cache.Read(path));
        File.WriteAllText(path, "to nie jest cache");
        Assert.Null(M1Cache.Read(path));
    }

    [Fact]
    public void State_RoundTrips_And_BadFile_IsNull()
    {
        using var t = new TempDir();
        var p = M1Cache.StatePath(t.Path, "MGC");
        Assert.Null(M1Cache.ReadState(p));
        M1Cache.WriteState(p, new CacheState { Symbol = "MGC", Days = { ["2026-01-02"] = 123 }, FirstTickTime = 99, LegacyDone = true });
        var s = M1Cache.ReadState(p)!;
        Assert.Equal(123, s.Days["2026-01-02"]); Assert.Equal(99, s.FirstTickTime); Assert.True(s.LegacyDone);
        File.WriteAllText(p, "{ nie json");
        Assert.Null(M1Cache.ReadState(p));
    }
}

public class CacheBuilderTests
{
    private static List<(DateTime, double, long, string)> DayTicks(DateTime day, int minutes, double basePrice)
    {
        var list = new List<(DateTime, double, long, string)>();
        for (var m = 0; m < minutes; m++)
        {
            list.Add((day.AddMinutes(m).AddSeconds(1), basePrice + m, 2, "K"));
            list.Add((day.AddMinutes(m).AddSeconds(30), basePrice + m + 0.25, 1, "S"));
        }
        return list;
    }

    private static string DayPath(string root, string sym, string day) => Path.Combine(root, "tiki", sym, day + ".parquet");

    [Fact]
    public void Build_Then_Incremental_Adds_Only_New_Days()
    {
        using var arch = new TempDir(); using var cache = new TempDir();
        TestParquet.WriteTicks(DayPath(arch.Path, "MGC", "2026-03-02"), DayTicks(new DateTime(2026, 3, 2, 14, 0, 0), 10, 100));
        TestParquet.WriteTicks(DayPath(arch.Path, "MGC", "2026-03-03"), DayTicks(new DateTime(2026, 3, 3, 14, 0, 0), 10, 200));
        // plik z '_' i śmieć w katalogu — pomijane
        TestParquet.WriteTicks(Path.Combine(arch.Path, "tiki", "MGC", "_wzorzec.parquet"), DayTicks(new DateTime(2026, 3, 1, 14, 0, 0), 5, 1));

        var b = new CacheBuilder(arch.Path, cache.Path);
        var reports = new List<BuildProgress>();
        var bars = b.EnsureBuilt(Instrument.Mgc, new SyncProgress(reports));
        Assert.Equal(20, bars.Length);
        Assert.Equal(2, reports.Max(r => r.Total));
        Assert.True(bars.Zip(bars.Skip(1)).All(p => p.First.Time < p.Second.Time));
        Assert.Equal(3, bars[0].Volume);  // 2 + 1 (K i S)
        Assert.Equal(2, bars[0].Buy); Assert.Equal(1, bars[0].Sell);

        // drugi start bez zmian: nic do budowy
        reports.Clear();
        var again = b.EnsureBuilt(Instrument.Mgc, new SyncProgress(reports));
        Assert.Empty(reports);
        Assert.Equal(20, again.Length);

        // nowy dzień: dobudowuje 1 dzień
        TestParquet.WriteTicks(DayPath(arch.Path, "MGC", "2026-03-04"), DayTicks(new DateTime(2026, 3, 4, 14, 0, 0), 10, 300));
        var third = b.EnsureBuilt(Instrument.Mgc, new SyncProgress(reports));
        Assert.Equal(1, reports.Max(r => r.Total));
        Assert.Equal(30, third.Length);

        // wynik inkrementalny == budowa od zera
        using var cache2 = new TempDir();
        var full = new CacheBuilder(arch.Path, cache2.Path).EnsureBuilt(Instrument.Mgc);
        Assert.Equal(full, third);
        // i zgodny z tym, co leży na dysku
        Assert.Equal(third, M1Cache.Read(M1Cache.BinPath(cache.Path, "MGC")));
    }

    [Fact]
    public void Build_Across_Checkpoints_Equals_Single_Merge()
    {
        using var arch = new TempDir(); using var cache = new TempDir();
        var start = new DateTime(2026, 1, 1, 14, 0, 0);
        for (var d = 0; d < 230; d++) // więcej niż dwa punkty kontrolne (co 100 dni)
        {
            var day = start.AddDays(d);
            TestParquet.WriteTicks(DayPath(arch.Path, "MGC", day.ToString("yyyy-MM-dd")), DayTicks(day, 2, 1000 + d));
        }
        var bars = new CacheBuilder(arch.Path, cache.Path).EnsureBuilt(Instrument.Mgc);
        Assert.Equal(460, bars.Length);
        Assert.True(bars.Zip(bars.Skip(1)).All(p => p.First.Time < p.Second.Time));
        Assert.Equal(1000 + 229, bars[^2].Open);
        Assert.Equal(bars, M1Cache.Read(M1Cache.BinPath(cache.Path, "MGC")));
        Assert.Equal(230, M1Cache.ReadState(M1Cache.StatePath(cache.Path, "MGC"))!.Days.Count);
    }

    [Fact]
    public void Changed_Day_File_Is_Rebuilt_And_Overwrites_Its_Minutes()
    {
        using var arch = new TempDir(); using var cache = new TempDir();
        var p = DayPath(arch.Path, "MGC", "2026-03-02");
        TestParquet.WriteTicks(p, DayTicks(new DateTime(2026, 3, 2, 14, 0, 0), 5, 100));
        var b = new CacheBuilder(arch.Path, cache.Path);
        Assert.Equal(5, b.EnsureBuilt(Instrument.Mgc).Length);
        TestParquet.WriteTicks(p, DayTicks(new DateTime(2026, 3, 2, 14, 0, 0), 8, 500)); // plik dopisany (inny rozmiar)
        var bars = b.EnsureBuilt(Instrument.Mgc);
        Assert.Equal(8, bars.Length);
        Assert.Equal(500, bars[0].Open);
    }

    [Fact]
    public void Changed_Middle_Day_Equals_Full_Rebuild()
    {
        using var arch = new TempDir(); using var cache = new TempDir(); using var cache2 = new TempDir();
        for (var d = 1; d <= 3; d++)
            TestParquet.WriteTicks(DayPath(arch.Path, "MGC", $"2026-03-0{d}"), DayTicks(new DateTime(2026, 3, d, 14, 0, 0), 4, d * 100));
        var b = new CacheBuilder(arch.Path, cache.Path);
        b.EnsureBuilt(Instrument.Mgc);
        // zmiana dnia ŚRODKOWEGO (nie najnowszego) — pełne scalenie, nowsze dni muszą zostać
        TestParquet.WriteTicks(DayPath(arch.Path, "MGC", "2026-03-02"), DayTicks(new DateTime(2026, 3, 2, 14, 0, 0), 6, 777));
        var merged = b.EnsureBuilt(Instrument.Mgc);
        var full = new CacheBuilder(arch.Path, cache2.Path).EnsureBuilt(Instrument.Mgc);
        Assert.Equal(full, merged);
        Assert.Equal(14, merged.Length);
        Assert.Equal(merged, M1Cache.Read(M1Cache.BinPath(cache.Path, "MGC")));
    }

    [Fact]
    public void Es_TwoContracts_Are_Split_Before_Building_M1()
    {
        using var arch = new TempDir(); using var cache = new TempDir();
        var day = new DateTime(2026, 3, 2, 14, 0, 0);
        var ticks = new List<(DateTime, double, long, string)>();
        for (var m = 0; m < 6; m++)
        {
            ticks.Add((day.AddMinutes(m).AddSeconds(1), 5000 + m, 10, "K"));   // front
            ticks.Add((day.AddMinutes(m).AddSeconds(2), 4940 + m, 1, "S"));    // back — skok ~60 pkt w obie strony
        }
        TestParquet.WriteTicks(DayPath(arch.Path, "ES", "2026-03-02"), ticks);
        var bars = new CacheBuilder(arch.Path, cache.Path).EnsureBuilt(Instrument.Es);
        Assert.Equal(6, bars.Length);
        Assert.All(bars, b => Assert.True(b.Low >= 5000));
        Assert.All(bars, b => Assert.Equal(0, b.Sell));
    }

    [Fact]
    public void Nq_Legacy_Fills_Period_Before_First_Tick_Only()
    {
        using var arch = new TempDir(); using var cache = new TempDir();
        var tick0 = new DateTime(2026, 3, 2, 14, 0, 0);
        TestParquet.WriteTicks(DayPath(arch.Path, "MNQ", "2026-03-02"), DayTicks(tick0, 4, 100));
        // legacy: 6 minut, 3 przed pierwszym tickiem i 3 nachodzące na okres ticków (te mają zostać pominięte)
        TestParquet.WriteLegacy(Path.Combine(arch.Path, "parquet", "MNQ", "M1.parquet"),
            Enumerable.Range(-3, 6).Select(i => (tick0.AddMinutes(i), 1.0, 7L)).ToList());
        var bars = new CacheBuilder(arch.Path, cache.Path).EnsureBuilt(Instrument.Nq);
        Assert.Equal(7, bars.Length);
        Assert.Equal(7, bars[0].Volume); Assert.Equal(0, bars[0].Buy);
        Assert.Equal(7, bars[2].Volume);
        Assert.Equal(3, bars[3].Volume);       // minuta z ticków
        Assert.Equal(100, bars[3].Open);
    }

    [Fact]
    public void MaxDays_Limits_Build_To_Last_N_Days()
    {
        using var arch = new TempDir(); using var cache = new TempDir();
        for (var d = 1; d <= 5; d++)
            TestParquet.WriteTicks(DayPath(arch.Path, "MGC", $"2026-03-0{d}"), DayTicks(new DateTime(2026, 3, d, 14, 0, 0), 3, d));
        var bars = new CacheBuilder(arch.Path, cache.Path).EnsureBuilt(Instrument.Mgc, maxDays: 2);
        Assert.Equal(6, bars.Length);
    }

    private sealed class SyncProgress(List<BuildProgress> sink) : IProgress<BuildProgress>
    {
        public void Report(BuildProgress value) => sink.Add(value);
    }
}
