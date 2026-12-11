using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

[Collection("instruments")]
public class TickImportTests
{
    private static long Us(int y, int mo, int d, int h, int mi = 0, int s = 0, int ms = 0) =>
        (new DateTime(y, mo, d, h, mi, s, ms, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;

    [Fact]
    public void Writer_RoundTrips_Through_App_Reader()
    {
        using var t = new TempData();
        var p = Path.Combine(t.Dir, "2026-08-18.parquet");
        long[] ts = [Us(2026, 8, 18, 13, 30), Us(2026, 8, 18, 13, 30, 0, 250), Us(2026, 8, 18, 13, 31)];
        TickWriter.WriteDay(p, ts, [100.25, 100.5, 100.0], [1, 3, 2], [TickDay.AggrBuy, TickDay.AggrSell, 0], 0, 3);
        var d = ParquetReaders.ReadTicks(p);
        Assert.Equal(3, d.Count);
        Assert.Equal(ts, d.TimeUs.Take(3));
        Assert.Equal([100.25, 100.5, 100.0], d.Price.Take(3));
        Assert.Equal([1L, 3, 2], d.Volume.Take(3));
        Assert.Equal([TickDay.AggrBuy, TickDay.AggrSell, (byte)0], d.Aggressor.Take(3));
        Assert.False(File.Exists(p + ".tmp"));
    }

    [Fact]
    public void Csv_Import_Splits_Utc_Days_Creates_Instrument_And_Builds_M1()
    {
        using var t = new TempData();
        var src = Path.Combine(t.Dir, "src", "gold.csv");
        t.Write("src/gold.csv", """
            time,bid,ask,volume
            2026-08-17T23:59:59.500Z,2500.10,2500.30,2
            2026-08-18 00:00:00.100,2500.20,2500.40,1
            2026-08-18 00:00:30.000,2500.50,2500.60,1
            2026-08-18 00:01:10.000,2500.00,2500.20,4
            """);
        var r = TickImport.Run(src, t.Dir, "GOLD", new InstrumentDef { PointValue = 100, AllDay = true });
        Assert.True(r.Ok, r.Summary());
        Assert.Equal(4, r.Ticks);
        Assert.Equal(["2026-08-17", "2026-08-18"], r.Days.Keys);
        Assert.True(r.HasBidAsk);
        Assert.False(r.HasAggressor);
        Assert.Equal(2, r.Written.Count);
        var g = Instrument.Find("GOLD")!;
        Assert.Equal(TickDataKind.Quotes, g.DataKind);             // brak agresora → quotes
        Assert.Equal(0.1, g.TickSize, 9);                          // podpowiedź z cen
        var d = ParquetReaders.ReadTicks(Path.Combine(t.Dir, "tiki", "GOLD", "2026-08-18.parquet"));
        Assert.Equal(3, d.Count);
        Assert.Equal(2500.20, d.Price[0], 9);                      // cena = bid
        Assert.True(File.Exists(src));                             // źródło zostaje

        var svc = new ChartDataService(t.Dir, Path.Combine(t.Dir, "cache"));
        var m1 = svc.LoadM1(g);
        Assert.Equal(3, m1.Length);                                // 23:59, 00:00, 00:01
        Assert.Equal(2500.20, m1[1].Open, 9);
        Assert.Equal(2500.50, m1[1].Close, 9);
        Assert.Equal(2, m1[1].Volume);
    }

    [Theory]
    [InlineData("time,price\n2026-08-18 10:00:00,100\nnot-a-time,101\n", "row 3: bad time")]
    [InlineData("time,price\n2026-08-18 10:00:01,100\n2026-08-18 10:00:00,101\n", "not sorted")]
    [InlineData("time,price\n2026-08-18 10:00:00,-5\n", "price must be > 0")]
    [InlineData("time,price,volume\n2026-08-18 10:00:00,5,-1\n", "volume must be >= 0")]
    [InlineData("when,price\n2026-08-18 10:00:00,5\n", "no time column")]
    [InlineData("time,size\n2026-08-18 10:00:00,5\n", "no price column")]
    [InlineData("time,price\n123456789,5\n", "out of range")]
    public void Bad_Files_Are_Rejected_And_Nothing_Is_Written(string csv, string error)
    {
        using var t = new TempData();
        t.Write("in.csv", csv);
        var r = TickImport.Run(Path.Combine(t.Dir, "in.csv"), t.Dir, "BAD1", new InstrumentDef { TickSize = 1, PointValue = 1 });
        Assert.False(r.Ok);
        Assert.Contains(r.Errors, e => e.Contains(error, StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(t.Dir, "tiki")));
        Assert.Null(Instrument.Find("BAD1"));
        Assert.StartsWith("Not imported", r.Summary());
    }

    [Fact]
    public void Built_In_Instruments_Cannot_Be_Overwritten()
    {
        using var t = new TempData();
        t.Write("in.csv", "time,price\n2026-08-18 10:00:00,5\n");
        var r = TickImport.Run(Path.Combine(t.Dir, "in.csv"), t.Dir, "MNQ");
        Assert.Contains("built-in", Assert.Single(r.Errors));
    }

    [Fact]
    public void Trades_With_Side_Epoch_And_Time_Zone()
    {
        using var t = new TempData();
        var ms = Us(2026, 8, 18, 14, 30) / 1000;
        t.Write("a.csv", $"ts;price;size;side\n{ms};29660.25;3;B\n{ms + 5};29660.5;1;A\n{ms + 9};29660.5;2;N\n");
        var r = TickImport.Run(Path.Combine(t.Dir, "a.csv"), t.Dir, "NQX", new InstrumentDef { TickSize = 0.25, PointValue = 20 });
        Assert.True(r.Ok, r.Summary());
        Assert.Equal(TickDataKind.Trades, Instrument.Find("NQX")!.DataKind);
        var d = ParquetReaders.ReadTicks(Path.Combine(t.Dir, "tiki", "NQX", "2026-08-18.parquet"));
        Assert.Equal([TickDay.AggrBuy, TickDay.AggrSell, (byte)0], d.Aggressor.Take(3));
        Assert.Equal(Us(2026, 8, 18, 14, 30), d.TimeUs[0]);

        // czas lokalny Nowego Jorku bez przesunięcia → UTC
        Assert.Equal(Us(2026, 8, 18, 13, 30), TickImport.ParseTime("2026-08-18 09:30:00", MarketTime.NewYork));
        Assert.Equal(Us(2026, 8, 18, 13, 30), TickImport.ParseTime("2026.08.18 13:30:00.000", null));
        Assert.Equal(Us(2026, 8, 18, 13, 30), TickImport.ParseTime((Us(2026, 8, 18, 13, 30) * 1000).ToString(), null));   // ns
        Assert.Equal(Us(2026, 8, 18, 13, 30), TickImport.ParseTime((Us(2026, 8, 18, 13, 30) / 1_000_000).ToString(), null));   // s
    }

    [Fact]
    public void Parquet_Source_Is_Imported_Into_Existing_Instrument()
    {
        using var t = new TempData();
        InstrumentCatalog.Save(t.Dir, new InstrumentDef { Name = "ESX", TickSize = 0.25, PointValue = 50 });
        var src = Path.Combine(t.Dir, "src", "x.parquet");
        TestParquet.WriteTicks(src, [(new DateTime(2026, 8, 18, 13, 30, 0), 6400.25, 2, "K"), (new DateTime(2026, 8, 18, 13, 30, 1), 6400.5, 1, "S")]);
        var r = TickImport.Run(src, t.Dir, "ESX");
        Assert.True(r.Ok, r.Summary());
        Assert.Equal(2, r.Ticks);
        Assert.True(r.HasAggressor);
        var d = ParquetReaders.ReadTicks(Path.Combine(t.Dir, "tiki", "ESX", "2026-08-18.parquet"));
        Assert.Equal(6400.25, d.Price[0]);
        Assert.Equal(TickDay.AggrSell, d.Aggressor[1]);
        // ponowny import: plik dnia podmieniony, ostrzeżenie w raporcie
        var r2 = TickImport.Run(src, t.Dir, "ESX");
        Assert.Contains(r2.Warnings, w => w.Contains("replaced", StringComparison.Ordinal));
        Assert.False(TickImport.Run(src, t.Dir, "ESX", o: new ImportOptions { Overwrite = false }).Written.Count > 0);
    }

    [Fact]
    public void Guess_Tick()
    {
        Assert.Equal(0.25, TickImport.GuessTick([100, 100.25, 100.75]));
        Assert.Equal(0.00001, TickImport.GuessTick([1.10001, 1.10002, 1.10005])!.Value, 12);
        Assert.Null(TickImport.GuessTick([5]));
    }
}
