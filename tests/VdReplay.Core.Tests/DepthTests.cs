using System.Text.Json.Nodes;
using Parquet;
using VdReplay.Core.Mcp;
using Parquet.Schema;
using VdReplay.Core.Depth;

namespace VdReplay.Core.Tests;

/// <summary>Księga (e7d): format pliku, aliasy kolumn, migawka na czas t, luki = pusto, granice dnia, prawdziwe nagranie MNQ.</summary>
public class DepthTests
{
    private static readonly DateTime D0 = new(2026, 8, 18, 14, 30, 0, DateTimeKind.Utc);
    internal static long Us(DateTime t) => (t - DateTime.UnixEpoch).Ticks / 10;

    internal sealed record R(DateTime T, string Side, double Price, int Size, int Orders = 1);

    internal static string TempDir() { var d = Path.Combine(Path.GetTempPath(), "vdr-depth-test-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }

    /// <summary>Plik jak z nagrywarki (polskie kolumny, float/int32/int16, timestamp ns bez strefy) albo z angielskimi aliasami (double/int64, czas int64 ns).</summary>
    internal static void Write(string path, IEnumerable<R> rows, bool english = false) => WriteAsync(path, rows, english).GetAwaiter().GetResult();

    private static async Task WriteAsync(string path, IEnumerable<R> rows, bool english)
    {
        var l = rows.ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var fs = File.Create(path);
        if (!english)
        {
            var fT = new DateTimeDataField("ts", DateTimeFormat.Timestamp, isAdjustedToUTC: false, unit: DateTimeTimeUnit.Nanos, isNullable: false);
            var fS = new DataField<string>("strona"); var fP = new DataField<float>("cena"); var fZ = new DataField<int>("rozmiar"); var fO = new DataField<short>("zlecen");
            await using var w = await ParquetWriter.CreateAsync(new ParquetSchema(fT, fS, fP, fZ, fO), fs);
            using var g = w.CreateRowGroup();
            await g.WriteAsync<DateTime>(fT, l.Select(r => r.T).ToArray().AsMemory());
            await g.WriteAsync(fS, l.Select(r => r.Side).ToArray());
            await g.WriteAsync<float>(fP, l.Select(r => (float)r.Price).ToArray().AsMemory());
            await g.WriteAsync<int>(fZ, l.Select(r => r.Size).ToArray().AsMemory());
            await g.WriteAsync<short>(fO, l.Select(r => (short)r.Orders).ToArray().AsMemory());
        }
        else
        {
            var fT = new DataField<long>("ts"); var fS = new DataField<string>("side"); var fP = new DataField<double>("price"); var fZ = new DataField<long>("size");
            await using var w = await ParquetWriter.CreateAsync(new ParquetSchema(fT, fS, fP, fZ), fs);
            using var g = w.CreateRowGroup();
            await g.WriteAsync<long>(fT, l.Select(r => Us(r.T) * 1000).ToArray().AsMemory());
            await g.WriteAsync(fS, l.Select(r => r.Side).ToArray());
            await g.WriteAsync<double>(fP, l.Select(r => r.Price).ToArray().AsMemory());
            await g.WriteAsync<long>(fZ, l.Select(r => (long)r.Size).ToArray().AsMemory());
        }
    }

    /// <summary>Migawki co 250 ms przez <paramref name="seconds"/> s: 3 bidy i 3 aski wokół 100 (rozmiar = numer migawki + poziom).</summary>
    internal static List<R> Snaps(DateTime from, int seconds, int skipFrom = -1, int skipTo = -1)
    {
        var res = new List<R>();
        for (var k = 0; k < seconds * 4; k++)
        {
            if (k >= skipFrom && k < skipTo) continue;
            var t = from.AddMilliseconds(250 * k);
            for (var lv = 0; lv < 3; lv++)
            {
                res.Add(new R(t, "B", 100 - 0.25 * lv, k + lv + 1, lv + 1));
                res.Add(new R(t, "A", 100.25 + 0.25 * lv, k + lv + 10, lv + 2));
            }
        }
        return res;
    }

    [Fact]
    public void Migawka_na_czas_t_ostatnia_nie_pozniejsza_bidy_malejaco_aski_rosnaco()
    {
        var dir = TempDir();
        Write(Path.Combine(dir, "MNQ", "2026-08-18.parquet"), Snaps(D0, 10));
        var st = new DepthStore([dir]);
        var day = st.Load("MNQ", new DateOnly(2026, 8, 18));
        Assert.Null(st.Error("MNQ", new DateOnly(2026, 8, 18)));
        Assert.NotNull(day);
        Assert.Equal(40, day.Count);
        Assert.Equal(240, day.Rows);
        Assert.Equal(Us(D0), day.FirstUs);

        var b = day.At(Us(D0.AddMilliseconds(1100)))!;   // migawka k=4 (1,000 s)
        Assert.Equal(Us(D0.AddMilliseconds(1000)), b.SnapshotUs);
        Assert.Equal([100, 99.75, 99.5], b.Bids.Select(x => x.Price));
        Assert.Equal([100.25, 100.5, 100.75], b.Asks.Select(x => x.Price));
        Assert.Equal(5, b.Bids[0].Size); Assert.Equal(14, b.Asks[0].Size); Assert.Equal(2, b.Asks[0].Orders);
        Assert.Equal(100, b.BestBid); Assert.Equal(100.25, b.BestAsk);
        Assert.Single(day.At(Us(D0.AddMilliseconds(1000)), 1)!.Bids);   // top N
        Assert.Equal(Us(D0.AddMilliseconds(1000)), day.At(Us(D0.AddMilliseconds(1000)))!.SnapshotUs);   // dokładnie na czasie migawki

        Assert.Null(day.At(Us(D0) - 1));                                                    // przed pierwszą migawką
        Assert.NotNull(day.At(Us(D0.AddSeconds(9.75)) + DepthDay.DefaultMaxHoldUs));       // ostatnia trzyma się 3 s
        Assert.Null(day.At(Us(D0.AddSeconds(9.75)) + DepthDay.DefaultMaxHoldUs + 1));      // potem pusto
        Assert.Null(st.At("MNQ", Us(D0.AddHours(3))));
        Assert.Equal(day.IndexAt(Us(D0.AddSeconds(5))), day.LowerBound(Us(D0.AddSeconds(5))));
    }

    [Fact]
    public void Luka_z_pliku_przerw_i_dluga_cisza_daja_pusta_ksiege()
    {
        var dir = TempDir();
        // migawki 0..30 s, ale bez 10–20 s (cisza 10 s, dłuższa niż 3 s trzymania stanu)
        var p = Path.Combine(dir, "MNQ", "2026-08-18.parquet");
        Write(p, Snaps(D0, 30, 40, 80));
        File.WriteAllLines(Path.Combine(dir, "MNQ", "2026-08-18-przerwy.txt"),
            ["# luki nagrywania", "2026-08-18T14:30:25+00:00 -> 2026-08-18T14:30:26+00:00", "zła linia"]);
        var day = new DepthStore([dir]).Load("MNQ", new DateOnly(2026, 8, 18))!;
        Assert.Single(day.Gaps);
        Assert.NotNull(day.At(Us(D0.AddSeconds(9.9))));
        Assert.NotNull(day.At(Us(D0.AddSeconds(12))));     // 2,25 s po ostatniej migawce — jeszcze trzyma
        Assert.Null(day.At(Us(D0.AddSeconds(15))));        // cisza > 3 s: pusto, nie ciągnie starego stanu
        Assert.NotNull(day.At(Us(D0.AddSeconds(20))));
        Assert.Null(day.At(Us(D0.AddSeconds(25))));        // luka z pliku, choć migawki są
        Assert.Null(day.At(Us(D0.AddSeconds(26.9))));      // „do” bez ułamka obejmuje całą sekundę
        Assert.NotNull(day.At(Us(D0.AddSeconds(27))));
    }

    [Fact]
    public void Aliasy_angielskie_inne_typy_i_nieposortowane_wiersze()
    {
        var dir = TempDir();
        var rows = Snaps(D0, 2).Select(r => r with { Side = r.Side == "B" ? "bid" : "ask" }).ToList();
        rows.Reverse();   // czas malejąco, poziomy odwrotnie
        rows.Add(new R(D0, "bid", 99.25, 0));   // zerowy rozmiar = brak poziomu
        Write(Path.Combine(dir, "ES", "2026-08-18.parquet"), rows, english: true);
        var day = new DepthStore([dir]).Load("ES", new DateOnly(2026, 8, 18))!;
        Assert.Equal(8, day.Count);
        Assert.True(day.Times.Zip(day.Times.Skip(1)).All(z => z.First < z.Second));
        var b = day.At(Us(D0))!;
        Assert.Equal([100, 99.75, 99.5], b.Bids.Select(x => x.Price));
        Assert.Equal([100.25, 100.5, 100.75], b.Asks.Select(x => x.Price));
        Assert.Equal(0, b.Bids[0].Orders);   // bez kolumny orders
        Assert.Equal(1, DepthReader.SideOf("Ask")); Assert.Equal(0, DepthReader.SideOf("B")); Assert.Equal(1, DepthReader.SideOf("S"));
        Assert.Equal(1_000_000L, DepthReader.EpochToUs(1)); Assert.Equal(Us(D0), DepthReader.EpochToUs(Us(D0) * 1000)); Assert.Equal(Us(D0), DepthReader.EpochToUs(Us(D0)));
    }

    [Fact]
    public void Granice_dnia_plik_na_dobe_UTC_korzenie_i_brak_danych()
    {
        var a = TempDir(); var b = TempDir();
        var late = new DateTime(2026, 8, 18, 23, 59, 59, DateTimeKind.Utc);
        Write(Path.Combine(a, "MNQ", "2026-08-18.parquet"), Snaps(late, 1));
        Write(Path.Combine(b, "MNQ", "2026-08-19.parquet"), Snaps(late.AddSeconds(1), 1));
        Write(Path.Combine(b, "MNQ", "2026-08-18.parquet"), Snaps(D0, 1));   // drugi korzeń: przegrywa z pierwszym
        File.WriteAllText(Path.Combine(b, "MNQ", "notatka.parquet"), "x");
        var st = new DepthStore([a, null, b, a]);
        Assert.Equal(2, st.Roots.Count);
        Assert.Equal([new DateOnly(2026, 8, 18), new DateOnly(2026, 8, 19)], st.Days("MNQ"));
        Assert.Equal(new DateOnly(2026, 8, 18), DepthStore.UtcDay(Us(late.AddMilliseconds(999))));
        Assert.Equal(new DateOnly(2026, 8, 19), DepthStore.UtcDay(Us(late.AddSeconds(1))));
        Assert.Equal(Us(late.AddMilliseconds(750)), st.At("MNQ", Us(late.AddMilliseconds(999)))!.SnapshotUs);
        Assert.Equal(Us(late.AddSeconds(1)), st.At("MNQ", Us(late.AddSeconds(1)))!.SnapshotUs);   // północ UTC: już plik następnego dnia
        Assert.Null(st.At("MNQ", Us(D0)));                                                          // 18.08 z pierwszego korzenia (nie ma 14:30)
        Assert.False(st.HasSymbol("NQ"));
        Assert.Null(st.At("NQ", Us(D0)));
        Assert.Null(st.Load("MNQ", new DateOnly(2026, 8, 20)));
        Assert.False(new DepthStore([Path.Combine(a, "nie-ma")]).HasSymbol("MNQ"));

        // uszkodzony plik: brak danych + komunikat, bez wyjątku
        File.WriteAllText(Path.Combine(a, "MNQ", "2026-08-21.parquet"), "to nie parquet");
        var st2 = new DepthStore([a]);
        Assert.Null(st2.Load("MNQ", new DateOnly(2026, 8, 21)));
        Assert.NotNull(st2.Error("MNQ", new DateOnly(2026, 8, 21)));
    }

    [Fact]
    public void Pamiec_najwyzej_MaxDays_dni_i_wczytanie_w_tle()
    {
        var dir = TempDir();
        for (var d = 17; d <= 19; d++) Write(Path.Combine(dir, "MNQ", $"2026-08-{d}.parquet"), Snaps(new DateTime(2026, 8, d, 14, 0, 0, DateTimeKind.Utc), 1));
        var st = new DepthStore([dir], maxDays: 2);
        st.Load("MNQ", new DateOnly(2026, 8, 17)); st.Load("MNQ", new DateOnly(2026, 8, 18)); st.Load("MNQ", new DateOnly(2026, 8, 19));
        Assert.Equal(2, st.LoadedCount);
        Assert.Null(st.TryGet("MNQ", new DateOnly(2026, 8, 17)));
        Assert.True(st.LoadedBytes > 0);

        var st3 = new DepthStore([dir]);
        using var done = new ManualResetEventSlim();
        st3.Loaded += (_, _) => done.Set();
        Assert.Null(st3.GetOrRequest("MNQ", new DateOnly(2026, 8, 18)));
        Assert.True(done.Wait(10_000));
        Assert.NotNull(st3.GetOrRequest("MNQ", new DateOnly(2026, 8, 18)));
    }

    [Fact]
    public void Raster_srednia_w_przedziale_luka_pusta_wiersze_laczace_ticki()
    {
        var dir = TempDir();
        Write(Path.Combine(dir, "MNQ", "2026-08-18.parquet"), Snaps(D0, 30, 40, 80));   // cisza 10–20 s
        var day = new DepthStore([dir]).Load("MNQ", new DateOnly(2026, 8, 18))!;
        float[] b = new float[8], a = new float[8];
        // 1 s = migawki k=0..3; wiersz 0 = 100.25 (ask lv0), wiersz 1 = 100 (bid lv0); rozmiar bid lv0 = k+1 → średnia 2,5; ask lv0 = k+10 → 11,5
        Assert.Equal(4, DepthRaster.Column(day, Us(D0), Us(D0.AddSeconds(1)), 100.25, 0.25, 8, b, a));
        Assert.Equal(11.5f, a[0]); Assert.Equal(2.5f, b[1]); Assert.Equal(0f, b[0]); Assert.Equal(0f, a[1]);
        // przedział węższy niż migawki: stan z połowy przedziału
        Array.Clear(b); Array.Clear(a);
        Assert.Equal(1, DepthRaster.Column(day, Us(D0.AddMilliseconds(1010)), Us(D0.AddMilliseconds(1020)), 100.25, 0.25, 8, b, a));
        Assert.Equal(5f, b[1]);
        // w ciszy > 3 s: pusto
        Array.Clear(b); Array.Clear(a);
        Assert.Equal(0, DepthRaster.Column(day, Us(D0.AddSeconds(15)), Us(D0.AddSeconds(16)), 100.25, 0.25, 8, b, a));
        Assert.All(b, v => Assert.Equal(0f, v));
        // wiersz 0,5 pkt (2 ticki), granice w połowie ticka: pas 0 = 100.5 + 100.75, pas 1 = 100.25 (ask) + 100 (bid), pas 2 = 99.75 + 99.5
        Array.Clear(b); Array.Clear(a);
        DepthRaster.Column(day, Us(D0), Us(D0.AddMilliseconds(250)), 100.625, 0.5, 4, b, a);
        Assert.Equal(11f + 12f, a[0]);
        Assert.Equal(10f, a[1]); Assert.Equal(1f, b[1]);
        Assert.Equal(2f + 3f, b[2]);
        Assert.Equal(51f, DepthRaster.Percentile(Enumerable.Range(1, 101).Select(i => (float)i).ToArray(), 50));
        Assert.Equal(0f, DepthRaster.Percentile(new float[5], 90));
    }

    private const string RealDir = "<archive>/ksiega";

    [Fact]
    public void Prawdziwe_nagranie_MNQ_18_08_jesli_jest()
    {
        if (!File.Exists(Path.Combine(RealDir, "MNQ", "2026-08-18.parquet"))) return;
        var st = DepthStore.Default(null, null, "");
        var day = st.Load("MNQ", new DateOnly(2026, 8, 18))!;
        Assert.Equal(93211, day.Count);
        Assert.Equal(3728440, day.Rows);
        Assert.Equal(15, day.Gaps.Length);
        Assert.InRange(day.Bytes / 1048576.0, 35, 50);
        var b = day.At(Us(new DateTime(2026, 8, 18, 14, 35, 0, DateTimeKind.Utc)))!;
        Assert.Equal(20, b.Bids.Length); Assert.Equal(20, b.Asks.Length);
        Assert.True(b.BestBid < b.BestAsk);
        Assert.InRange(b.BestBid!.Value, 29600, 29700);   // ticki MNQ o 14:35 UTC ≈ 29651 — czas w pliku to UTC
        Assert.Null(day.At(Us(new DateTime(2026, 8, 18, 18, 6, 30, DateTimeKind.Utc))));   // luka z pliku przerw
        Assert.Null(day.At(Us(new DateTime(2026, 8, 18, 12, 0, 0, DateTimeKind.Utc))));    // przed nagraniem
    }
}

/// <summary>MCP vdr_depth / vdr_status / vdr_indicators z danymi księgi: nic po czasie replaya, skrót zakresu, brak danych = błąd z podpowiedzią.</summary>
public class McpDepthTests
{
    private static McpProtocol Proto(FakeVdrHost h) => new(VdrTools.All(h), _ => true, VdrTools.Instructions);
    private static async Task<JsonObject> Tool(McpProtocol p, string name, JsonObject? args = null)
    {
        var r = (JsonObject)(await p.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = name, ["arguments"] = args ?? [] } }, default))!;
        return (JsonObject)r["result"]!;
    }
    private static string Text(JsonObject r) => r["content"]![0]!["text"]!.GetValue<string>();

    [Fact]
    public async Task Depth_do_czasu_replaya_skrot_zakresu_status_i_lista_wskaznikow()
    {
        var t0 = new DateTime(2026, 8, 20, 14, 0, 0, DateTimeKind.Utc);
        var dir = DepthTests.TempDir();
        DepthTests.Write(Path.Combine(dir, "MNQ", "2026-08-20.parquet"), DepthTests.Snaps(t0, 30));
        var h = new FakeVdrHost { OpenId = "open", NowUs = DepthTests.Us(t0.AddSeconds(10)), DepthData = new DepthStore([dir]) };
        h.Ind.Heatmap = true;
        var p = Proto(h);

        var r = await Tool(p, "vdr_depth", new JsonObject { ["levels"] = 2 });
        var j = JsonNode.Parse(Text(r))!;
        Assert.False(j["empty"]!.GetValue<bool>());
        Assert.Equal(2, j["bids"]!.AsArray().Count);
        Assert.Equal(100, j["bestBid"]!.GetValue<double>());
        Assert.Equal(41, j["bids"]![0]!["size"]!.GetValue<int>());   // migawka k=40 (10,0 s) — nie późniejsza

        j = JsonNode.Parse(Text(await Tool(p, "vdr_depth", new JsonObject { ["time"] = "2026-08-20T14:00:25Z" })))!;   // przyszłość → przycięte do teraz
        Assert.Equal("2026-08-20T14:00:10Z", j["timeUtc"]!.GetValue<string>());
        Assert.Equal(41, j["bids"]![0]!["size"]!.GetValue<int>());

        j = JsonNode.Parse(Text(await Tool(p, "vdr_depth", new JsonObject { ["from"] = "2026-08-20T13:59:55Z", ["step_seconds"] = 5 })))!;
        var rows = j["rows"]!.AsArray();
        Assert.Equal(4, rows.Count);                                   // 13:59:55, 14:00:00, :05, :10
        Assert.True(rows[0]!["empty"]!.GetValue<bool>());
        Assert.Equal(1 + 2 + 3, rows[1]!["bidSize"]!.GetValue<int>());
        Assert.Equal(13, rows[3]!["biggestBid"]!["size"]!.GetValue<int>() - 30);

        var st = JsonNode.Parse(Text(await Tool(p, "vdr_status")))!;
        Assert.True(st["depth"]![0]!["bookAtReplayTime"]!.GetValue<bool>());
        Assert.Equal(1, st["depth"]![0]!["daysWithData"]!.GetValue<int>());

        var ind = Text(await Tool(p, "vdr_indicators"));
        Assert.Contains("heatmap", ind); Assert.Contains("vdr_depth", ind);

        var none = await Tool(Proto(new FakeVdrHost { OpenId = "open", NowUs = h.NowUs, DepthData = new DepthStore([Path.Combine(dir, "brak")]) }), "vdr_depth");
        Assert.True(none["isError"]!.GetValue<bool>());
        Assert.Contains("DEPTH-FORMAT", Text(none));
    }
}
