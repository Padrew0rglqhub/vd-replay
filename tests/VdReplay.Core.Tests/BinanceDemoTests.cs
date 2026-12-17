using System.IO.Compression;
using System.Text;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

/// <summary>Dane pokazowe Binance offline: syntetyczny zip z CSV i podstawiony fetcher — zero sieci.</summary>
[Collection("instruments")]
public class BinanceDemoTests
{
    private const string Header = "agg_trade_id,price,quantity,first_trade_id,last_trade_id,transact_time,is_buyer_maker,is_best_match\n";
    private const string Rows =
        "1,100000.10,0.00500000,1,1,1765152000000000,True,True\n"      // 2026-12-08 00:00:00 UTC (µs); buyer maker => agresor sprzedaje
        + "2,100000.20,0.25000000,2,3,1765152000500000,False,True\n"   // agresor kupuje
        + "3,100000.00,0.00000100,4,4,1765152001000000,True,True\n";   // ilość poniżej lota => 1

    private static byte[] Zip(string csv)
    {
        var ms = new MemoryStream();
        using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true))
        using (var w = new StreamWriter(za.CreateEntry("BTCUSDT-aggTrades-2026-12-08.csv").Open(), new UTF8Encoding(false))) w.Write(csv);
        return ms.ToArray();
    }

    [Fact]
    public void Csv_Maps_Buyer_Maker_To_Aggressor_Volume_And_Time()
    {
        var d = BinanceDemo.ParseZip(Zip(Header + Rows));
        Assert.Equal(3, d.Count);
        Assert.Equal(TickDay.AggrSell, d.Aggressor[0]);   // is_buyer_maker = true => agresor SPRZEDAJE
        Assert.Equal(TickDay.AggrBuy, d.Aggressor[1]);
        Assert.Equal(100000.10, d.Price[0], 9);
        Assert.Equal(5, d.Volume[0]);                      // 0.005 BTC = 5 lotów po 0.001
        Assert.Equal(250, d.Volume[1]);
        Assert.Equal(1, d.Volume[2]);                      // minimum 1
        Assert.Equal(1765152000000000L, d.TimeUs[0]);
        Assert.Equal(500_000, d.TimeUs[1] - d.TimeUs[0]);
    }

    [Fact]
    public void Csv_Without_Header_And_With_Millisecond_Time_Works_And_Sorts()
    {
        var csv = "2,10.0,1,1,1,1765152000500,false\n1,10.5,1,1,1,1765152000000,true\n";
        var d = BinanceDemo.ParseCsv(new MemoryStream(Encoding.UTF8.GetBytes(csv)));
        Assert.Equal(1765152000000000L, d.TimeUs[0]);
        Assert.Equal(TickDay.AggrSell, d.Aggressor[0]);    // po sortowaniu pierwszy jest tick z true
        Assert.Equal(10.5, d.Price[0], 9);
        Assert.Throws<InvalidDataException>(() => BinanceDemo.ParseCsv(new MemoryStream(Encoding.UTF8.GetBytes("1,2,3\n"))));
        Assert.Throws<InvalidDataException>(() => BinanceDemo.ParseCsv(new MemoryStream(Encoding.UTF8.GetBytes("1,10,1,1,1,1765152000000,maybe\n"))));
    }

    [Fact]
    public void Url_And_Last_Full_Week()
    {
        Assert.Equal("https://data.binance.vision/data/spot/daily/aggTrades/BTCUSDT/BTCUSDT-aggTrades-2026-12-08.zip", BinanceDemo.DayUrl("BTCUSDT", new DateOnly(2026, 12, 8)).ToString());
        // środa 16.12.2026 → poprzedni tydzień pon 7.12 – niedz 13.12
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), BinanceDemo.LastFullWeek(new DateOnly(2026, 12, 16)));
        // w poniedziałek ostatni pełny tydzień to ten, który właśnie się skończył
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), BinanceDemo.LastFullWeek(new DateOnly(2026, 12, 14)));
        // w niedzielę jeszcze poprzedni (bieżący się nie skończył)
        Assert.Equal((new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 6)), BinanceDemo.LastFullWeek(new DateOnly(2026, 12, 13)));
    }

    [Fact]
    public async Task Download_Writes_Trades_With_Aggressor_Skips_Ready_And_Builds_Chart()
    {
        using var t = new TempData();
        var calls = new List<string>();
        Task<byte[]?> Fake(Uri u, CancellationToken ct)
        {
            calls.Add(u.AbsolutePath);
            return Task.FromResult<byte[]?>(u.AbsolutePath.EndsWith("2026-12-08.zip", StringComparison.Ordinal) ? Zip(Header + Rows) : []);
        }
        var d = new BinanceDemo(Fake);
        var r = await d.DownloadAsync("BTCUSDT", new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 12), t.Dir, todayUtc: new DateOnly(2026, 12, 9));
        Assert.True(r.Ok, r.Summary());
        Assert.Equal(["2026-12-08"], r.Written);          // 09.12 (dziś) i później pominięte
        Assert.Single(calls);
        Assert.Equal(3, r.Ticks);

        var inst = Instrument.Find("BTCUSDT")!;
        Assert.True(inst.IsUser);
        Assert.Equal(TickDataKind.Trades, inst.DataKind);
        var day = ParquetReaders.ReadTicks(Path.Combine(t.Dir, "tiki", "BTCUSDT", "2026-12-08.parquet"));
        Assert.Equal(3, day.Count);
        Assert.Equal(TickDay.AggrSell, day.Aggressor[0]);
        Assert.Equal(TickDay.AggrBuy, day.Aggressor[1]);
        Assert.Equal(250, day.Volume[1]);
        var m1 = new ChartDataService(t.Dir, Path.Combine(t.Dir, "cache")).LoadM1(inst);
        Assert.True(m1.Length >= 1);

        calls.Clear();
        var r2 = await d.DownloadAsync("BTCUSDT", new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 8), t.Dir, todayUtc: new DateOnly(2026, 12, 9));
        Assert.Empty(calls);
        Assert.Equal(["2026-12-08"], r2.Skipped);
    }

    [Fact]
    public async Task Download_Stops_On_Error_And_On_Cancel()
    {
        using var t = new TempData();
        var d = new BinanceDemo((u, ct) => throw new HttpRequestException("boom"));
        var r = await d.DownloadAsync("BTCUSDT", new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 8), t.Dir, todayUtc: new DateOnly(2026, 12, 20));
        Assert.False(r.Ok);
        Assert.Contains("boom", r.Errors[0]);
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var r2 = await d.DownloadAsync("BTCUSDT", new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 8), t.Dir, ct: cts.Token, todayUtc: new DateOnly(2026, 12, 20));
        Assert.True(r2.Cancelled);
    }

    [Fact]
    public void Tour_Flag_Is_Off_By_Default_And_Survives_Save_Load()
    {
        using var t = new TempData();
        var store = new SettingsStore(t.Dir);
        var s = store.Load();
        Assert.True(TourState.ShouldAutoStart(s));
        TourState.MarkSeen(s);
        store.Save(s);
        Assert.False(TourState.ShouldAutoStart(store.Load()));
        Assert.Contains("\"tourSeen\"", File.ReadAllText(store.FilePath), StringComparison.OrdinalIgnoreCase);
    }
}
