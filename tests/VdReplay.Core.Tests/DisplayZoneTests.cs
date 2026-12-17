using System.Runtime.CompilerServices;
using VdReplay.Core.Ai;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>Testy liczą w strefie wykresu Europe/Warsaw niezależnie od strefy maszyny (domyślnie <see cref="MarketTime.Display"/> = strefa systemu).</summary>
internal static class TestZone
{
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Init() => MarketTime.SetDisplay("Europe/Warsaw");
#pragma warning restore CA2255
}

/// <summary>e7a: strefa wykresu do wyboru — konwersje przez DST (USA i UE zmieniają czas w różnych tygodniach), separatory i History w innej strefie.</summary>
public class DisplayZoneTests
{
    private static readonly TimeZoneInfo Ny = MarketTime.NewYork, Wa = MarketTime.Warsaw;
    private static long U(int y, int mo, int d, int h, int mi = 0) => (long)(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds;
    private static string Hm(long sec, TimeZoneInfo tz) => MarketTime.ToZone(sec, tz).ToString("dd.MM HH:mm");

    [Theory]
    [InlineData(2026, 3, 5, 14, 30, "05.03 09:30", "05.03 15:30")]    // obie strefy zimą: 6 h różnicy
    [InlineData(2026, 3, 16, 13, 30, "16.03 09:30", "16.03 14:30")]   // USA już latem (od 08.03), UE jeszcze zimą: 5 h
    [InlineData(2026, 3, 30, 13, 30, "30.03 09:30", "30.03 15:30")]   // obie latem (UE od 29.03): 6 h
    [InlineData(2026, 10, 28, 13, 30, "28.10 09:30", "28.10 14:30")]  // UE już zimą (od 25.10), USA jeszcze latem (do 01.11): 5 h
    [InlineData(2026, 11, 3, 14, 30, "03.11 09:30", "03.11 15:30")]   // obie zimą
    public void Conversions_Follow_Dst_In_Both_Zones(int y, int mo, int d, int h, int mi, string ny, string wa)
    {
        var s = U(y, mo, d, h, mi);
        Assert.Equal(ny, Hm(s, Ny));
        Assert.Equal(wa, Hm(s, Wa));
        Assert.Equal(s, MarketTime.FromZone(MarketTime.ToZone(s, Ny), Ny));
        Assert.Equal(s, MarketTime.FromZone(MarketTime.ToZone(s, Wa), Wa));
    }

    [Fact]
    public void FromZone_Gap_And_Double_Hour()
    {
        // 29.03.2026 02:30 w Warszawie nie istnieje → 03:30 CEST = 01:30 UTC; 25.10.2026 02:30 jest dwa razy → wcześniejsza (letnia) = 00:30 UTC
        Assert.Equal(U(2026, 3, 29, 1, 30), MarketTime.FromZone(new DateTime(2026, 3, 29, 2, 30, 0), Wa));
        Assert.Equal(U(2026, 10, 25, 0, 30), MarketTime.FromZone(new DateTime(2026, 10, 25, 2, 30, 0), Wa));
        // 08.03.2026 02:30 w Nowym Jorku nie istnieje → 03:30 EDT = 07:30 UTC
        Assert.Equal(U(2026, 3, 8, 7, 30), MarketTime.FromZone(new DateTime(2026, 3, 8, 2, 30, 0), Ny));
    }

    [Fact]
    public void Labels_Of_Popular_Zones()
    {
        Assert.Equal("New York", MarketTime.LabelOf(Ny));
        Assert.Equal("Warsaw", MarketTime.LabelOf(Wa));
        Assert.Equal("UTC", MarketTime.LabelOf(TimeZoneInfo.Utc));
        Assert.Equal("Tokyo", MarketTime.LabelOf(MarketTime.TryZone("Asia/Tokyo")!));
        Assert.Null(MarketTime.TryZone("Nowhere/Nothing"));
        Assert.Equal(8, MarketTime.Popular.Length);
        Assert.All(MarketTime.Popular.Where(p => p.Id is not null), p => Assert.NotNull(MarketTime.TryZone(p.Id)));
    }

    private static Candle[] Cs(params long[] t) => t.Select(x => new Candle { Time = x, Open = 1, High = 1, Low = 1, Close = 1 }).ToArray();

    [Fact]
    public void Calendar_Separators_Follow_The_Chart_Zone_Day_Stays_In_New_York()
    {
        // 31.08 22:00 UTC = 01.09 00:00 Warszawa; 01.09 04:00 UTC = 01.09 00:00 Nowy Jork
        var c = Cs(U(2026, 8, 31, 21, 55), U(2026, 8, 31, 22, 0), U(2026, 9, 1, 3, 55), U(2026, 9, 1, 4, 0));
        Func<SepKind, bool> month = k => k == SepKind.Month;
        Assert.Equal([1], TimeSeparators.Find(c, 0, 3, Instrument.Nq, false, month, zone: Wa).Select(m => m.Index));
        Assert.Equal([3], TimeSeparators.Find(c, 0, 3, Instrument.Nq, false, month, zone: Ny).Select(m => m.Index));

        // dzień handlowy (18:00 NY) i jego etykieta — w każdej strefie wykresu ta sama świeca
        var d = Cs(U(2026, 8, 20, 21, 55), U(2026, 8, 20, 22, 0));
        Func<SepKind, bool> day = k => k == SepKind.Day;
        var a = TimeSeparators.Find(d, 0, 1, Instrument.Nq, false, day, zone: Wa);
        var b = TimeSeparators.Find(d, 0, 1, Instrument.Nq, false, day, zone: MarketTime.TryZone("Asia/Tokyo"));
        Assert.Equal(a, b);
        Assert.Equal(1, Assert.Single(a).Index);

        // godzina i minuta: etykiety w strefie wykresu (Tokio bez DST: +9)
        var h = TimeSeparators.Find(d, 0, 1, Instrument.Nq, false, k => k == SepKind.Hour, zone: MarketTime.TryZone("Asia/Tokyo"));
        Assert.Equal("07:00", Assert.Single(h).Label);
    }

    [Fact]
    public void Separator_Cache_Rebuilds_When_The_Zone_Changes()
    {
        var c = Cs(U(2026, 8, 31, 21, 55), U(2026, 8, 31, 22, 0), U(2026, 9, 1, 3, 55), U(2026, 9, 1, 4, 0));
        var cache = new SeparatorCache();
        cache.Update(c, 4, Instrument.Nq, false, k => k == SepKind.Month, zone: Wa);
        Assert.Equal(1, cache.Marks.Single().Index);
        cache.Update(c, 4, Instrument.Nq, false, k => k == SepKind.Month, zone: Wa);
        Assert.Equal(1, cache.FullBuilds);
        cache.Update(c, 4, Instrument.Nq, false, k => k == SepKind.Month, zone: Ny);
        Assert.Equal(2, cache.FullBuilds);
        Assert.Equal(3, cache.Marks.Single().Index);
    }

    [Fact]
    public void History_Days_Count_On_The_Chart_Zone_Clock()
    {
        // 1 day przed 08.03 12:00 NY (dzień zmiany czasu w USA) = 07.03 12:00 NY, czyli 23 h wstecz; w Warszawie ta sama chwila to zwykłe 24 h
        var r = MarketTime.FromZone(new DateTime(2026, 3, 8, 12, 0, 0), Ny);
        Assert.Equal(r - 23 * 3600, HistorySpan.Days(1).Boundary(r, Ny));
        Assert.Equal(r - 24 * 3600, HistorySpan.Days(1).Boundary(r, Wa));
    }
}

/// <summary>Zmiana globalnej strefy wykresu (bez równoległości — inne testy czytają <see cref="MarketTime.Display"/>).</summary>
[CollectionDefinition("DisplayZone", DisableParallelization = true)]
public class DisplayZoneCollection;

[Collection("DisplayZone")]
public class DisplayZoneSwitchTests
{
    [Fact]
    public void Switch_Fires_Once_And_Exports_Both_Time_Pairs()
    {
        var fired = 0;
        void H() => fired++;
        MarketTime.DisplayChanged += H;
        try
        {
            MarketTime.SetDisplay("America/New_York");
            MarketTime.SetDisplay("America/New_York");
            Assert.Equal(1, fired);
            Assert.Equal("New York", MarketTime.DisplayLabel);

            // trades.json: stałe pola PL (zgodność, /backtest) + czas i nazwa strefy usera
            var t0 = (new DateTime(2026, 8, 12, 13, 30, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;
            var acc = new SimAccount();
            var b = new SimBroker(acc.Spec, acc.StartBalance);
            b.SetMark("MNQ", 20000, t0);
            b.PlaceOrder("MNQ", 1, OrderType.Market, 1, sl: 19990, tp: 20030);
            b.OnTick("MNQ", t0 + 60_000_000L, 20030);
            var dir = Path.Combine(Path.GetTempPath(), "vdr-zone-" + Guid.NewGuid().ToString("N")[..8]);
            SimStore.Save(dir, acc, b, "id", "name");
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, SimStore.TradesFile))))
            {
                var row = doc.RootElement.GetProperty("trades")[0];
                string P(string n) => row.GetProperty(n).GetString()!;
                Assert.Equal("2026-08-12T15:30:00.000+02:00", P("entryPl"));
                Assert.Equal("2026-08-12T15:31:00.000+02:00", P("exitPl"));
                Assert.Equal("2026-08-12T09:30:00.000-04:00", P("entryLocal"));
                Assert.Equal("2026-08-12T09:31:00.000-04:00", P("exitLocal"));
                Assert.Equal("America/New_York", P("timeZone"));
            }
            var back = SimStore.LoadExport(dir)!;
            Assert.Equal("2026-08-12T15:30:00.000+02:00", back.Trades[0].EntryPl);
            Assert.Equal("2026-08-12T09:30:00.000-04:00", back.Trades[0].EntryLocal);
            Directory.Delete(dir, true);

            // asystent AI: UTC + czas strefy usera z nazwą
            var text = AssistantContext.Build("MNQ", ChartInterval.M1, (1_787_232_000L + 30) * 1_000_000L, [], 10);
            Assert.Contains("Replay time: 2026-08-20 13:20:30 UTC = 2026-08-20 09:20:30 America/New_York", text);
            // MCP: czas lokalny i strefa
            Assert.Equal("2026-08-20 09:20:00", Mcp.McpMarket.Local(1_787_232_000L));
            Assert.Equal("America/New_York", Mcp.McpMarket.Zone);
        }
        finally
        {
            MarketTime.DisplayChanged -= H;
            MarketTime.SetDisplay("Europe/Warsaw");
        }
        Assert.Equal(1, fired);   // handler odpięty przed powrotem do Warszawy
    }
}
