using System.Net;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

/// <summary>Dukascopy offline: syntetyczny plik .bi5 (200 rekordów, LZMA alone z Pythona) i podstawiony fetcher — zero sieci.</summary>
[Collection("instruments")]
public class DukascopyTests
{
    // 200 rekordów 20 B: ms, ask, bid (×0,001), askVol, bidVol; pierwszy: 0 ms, 2650118, 2649818; ostatni: 3383001 ms, 2650120, 2649817
    private const string Fixture = "XQAAQAD//////////wAAaQhp2DBBY4RXEAEoNzz/7jCDWlh7+HczhlP3RXRDTzCCKxiPSEBjwBWL2kw6YsfIjgAdGnUQmTaTR8klmdgJCg6s0iclSnmLdFmAjTi5/AjmQN72t6aFaieP+JLgL/KcFEL/SjCp/KFcJoAWj8LIQlDQLKlM7YddfoEibiJ8Ug8/neirR8yU5rlr7aYAguSYutULqS4r3jd44zVcqnqzifaqIrtuI2+9Bn3pqAayUPktqexbhLTE/SqrKaMcpf3W8bX2vE+YGUoB0dGJDggej8sSM3GHRGQQ4qj4OB6clSf5QEzxpOX4gn4/Eg1F0TKeo+PTO9x5x/QPcl5YA7cGSbTmD6Ia0F+Df+wvBF+58oun2d33giufRDe/uw4oh/D03GazEFBdYMsGR7z13PPbUlxlCTpR2XmASC1oNJg+PXT2YfldnPrBPbfmSdZdr9Sq657nW/0UcLkmDCHY4j0g0vMEUsD9MYqLf0j64JSZNyS10Cq9QRz/xdwmvTZTFBoyujvIB+rXH/mB5hEWPAd6LDuRbF37NX5p0Y1r3sAwHTSSTOSLDnGTmR42Kw1EvL/qnl2gX4OicEz91NwF6bYPYXHFNI6ER8QVC1xykCJuu3laAp1hl6NPEntytxHrNmPcgCmOEYuSr5poL1oEEgrC8AUW4r8xdKfpYJb0znbWrBQNriSguYy6k7rjQy0UrVLWl5O1vLc/fovVBc72rhxM/MaVbXZOEz/Fdf2Z6uTdvEnuDR5ic5JqubPYo2RThFSxKWIq/I44g7wqkzfAio1uOuQCzbZo89hBtF+uqPc1XdcQZvyWJJJTdom87a58kmn6nDQ6KhL9TTnrDx1DS0nKFpZ2ZIjVnZl8NMM/gkORq5CZwbjpSpRfbqYhS7mzdDux2pym14acQsJkwzTUGDRU7H4cc5+K+ZJa9yl/BnjTAuiDQzYJibGWaG3hREiAmzKFlEEZubmlOv2tUek5Immp9cd+gW5233alz6gcEH7TG4Ao8aMl4+o8ZWUL/s+E5kxHddz40GmUocfPFOknnBWqNHpm5Ab76HnudcjCnTiM3obN0fPVtSLeKagUwq+TnRt7agaA4svJhWEN0u9vBCVMAqwKcat4keqB+O5jPIRMx1yxdr7B0H4Vy6Sdkj7Xt7jdA/87eLQA";
    // ten sam strumień z zapisaną długością (4000 B) zamiast „nieznana + znacznik końca”
    private const string FixtureKnown = "XQAAQACgDwAAAAAAAAAAaQhp2DBBY4RXEAEoNzz/7jCDWlh7+HczhlP3RXRDTzCCKxiPSEBjwBWL2kw6YsfIjgAdGnUQmTaTR8klmdgJCg6s0iclSnmLdFmAjTi5/AjmQN72t6aFaieP+JLgL/KcFEL/SjCp/KFcJoAWj8LIQlDQLKlM7YddfoEibiJ8Ug8/neirR8yU5rlr7aYAguSYutULqS4r3jd44zVcqnqzifaqIrtuI2+9Bn3pqAayUPktqexbhLTE/SqrKaMcpf3W8bX2vE+YGUoB0dGJDggej8sSM3GHRGQQ4qj4OB6clSf5QEzxpOX4gn4/Eg1F0TKeo+PTO9x5x/QPcl5YA7cGSbTmD6Ia0F+Df+wvBF+58oun2d33giufRDe/uw4oh/D03GazEFBdYMsGR7z13PPbUlxlCTpR2XmASC1oNJg+PXT2YfldnPrBPbfmSdZdr9Sq657nW/0UcLkmDCHY4j0g0vMEUsD9MYqLf0j64JSZNyS10Cq9QRz/xdwmvTZTFBoyujvIB+rXH/mB5hEWPAd6LDuRbF37NX5p0Y1r3sAwHTSSTOSLDnGTmR42Kw1EvL/qnl2gX4OicEz91NwF6bYPYXHFNI6ER8QVC1xykCJuu3laAp1hl6NPEntytxHrNmPcgCmOEYuSr5poL1oEEgrC8AUW4r8xdKfpYJb0znbWrBQNriSguYy6k7rjQy0UrVLWl5O1vLc/fovVBc72rhxM/MaVbXZOEz/Fdf2Z6uTdvEnuDR5ic5JqubPYo2RThFSxKWIq/I44g7wqkzfAio1uOuQCzbZo89hBtF+uqPc1XdcQZvyWJJJTdom87a58kmn6nDQ6KhL9TTnrDx1DS0nKFpZ2ZIjVnZl8NMM/gkORq5CZwbjpSpRfbqYhS7mzdDux2pym14acQsJkwzTUGDRU7H4cc5+K+ZJa9yl/BnjTAuiDQzYJibGWaG3hREiAmzKFlEEZubmlOv2tUek5Immp9cd+gW5233alz6gcEH7TG4Ao8aMl4+o8ZWUL/s+E5kxHddz40GmUocfPFOknnBWqNHpm5Ab76HnudcjCnTiM3obN0fPVtSLeKagUwq+TnRt7agaA4svJhWEN0u9vBCVMAqwKcat4keqB+O5jPIRMx1yxdr7B0H4Vy6Sdkj7Xt7jdA/87eLQA";

    private static byte[] Bi5 => Convert.FromBase64String(Fixture);
    private static readonly DateOnly Tue = new(2026, 12, 8), Sat = new(2026, 12, 5);

    [Fact]
    public void Lzma_Decodes_End_Marker_And_Known_Size()
    {
        var a = Lzma.Decode(Bi5);
        var b = Lzma.Decode(Convert.FromBase64String(FixtureKnown));
        Assert.Equal(4000, a.Length);
        Assert.Equal(a, b);
        Assert.Empty(Lzma.Decode([]));
        var broken = Bi5; Array.Resize(ref broken, 100);
        Assert.Throws<InvalidDataException>(() => Lzma.Decode(broken));
    }

    [Fact]
    public void Hour_File_Is_Decoded_With_Multiplier_And_Zero_Based_Month_Url()
    {
        var hour = new DateTime(2026, 12, 8, 11, 0, 0, DateTimeKind.Utc);
        var t = Dukascopy.DecodeHour(Bi5, hour, 0.001);
        Assert.Equal(200, t.Count);
        Assert.Equal((hour - DateTime.UnixEpoch).Ticks / 10, t[0].Us);
        Assert.Equal(2649.818, t[0].Bid, 9);
        Assert.Equal(2650.118, t[0].Ask, 9);
        Assert.Equal(0.2f, t[0].BidVol);
        Assert.Equal((hour - DateTime.UnixEpoch).Ticks / 10 + 3_383_001_000L, t[^1].Us);
        Assert.Empty(Dukascopy.DecodeHour([], hour, 0.001));
        Assert.Equal("https://datafeed.dukascopy.com/datafeed/XAUUSD/2026/11/08/11h_ticks.bi5", Dukascopy.HourUrl("XAUUSD", hour).ToString());
        Assert.Equal("https://datafeed.dukascopy.com/datafeed/EURUSD/2026/00/31/23h_ticks.bi5", Dukascopy.HourUrl("EURUSD", new DateTime(2026, 1, 31, 23, 0, 0)).ToString());
    }

    [Fact]
    public async Task Download_Writes_Days_Skips_Ready_And_Empty_Days_And_Registers_Instrument()
    {
        using var t = new TempData();
        var calls = 0;
        Task<byte[]?> Fake(Uri u, CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<byte[]?>(u.AbsolutePath.EndsWith("/2026/11/08/11h_ticks.bi5", StringComparison.Ordinal) ? Bi5 : []);
        }
        var d = new Dukascopy(Fake);
        var gold = Dukascopy.Find("XAUUSD")!;
        var progress = new List<DukaProgress>();
        var r = await d.DownloadAsync(gold, Sat, Tue.AddDays(5), t.Dir, new SyncProgress<DukaProgress>(progress.Add), todayUtc: Tue.AddDays(1));
        Assert.True(r.Ok, r.Summary());
        Assert.Equal(["2026-12-08"], r.Written);                       // dziś (09.12) i później pominięte
        Assert.Equal(3, r.Empty.Count);                                 // sob, nd, pon bez ticków w podstawionym feedzie
        Assert.Equal(200, r.Ticks);
        Assert.Equal(4 * 24, calls);
        Assert.Contains(progress, p => p.Phase == "saved" && p.Day == "2026-12-08");

        var inst = Instrument.Find("XAUUSD")!;
        Assert.True(inst.IsUser);
        Assert.Equal(TickDataKind.Quotes, inst.DataKind);
        var day = ParquetReaders.ReadTicks(Path.Combine(t.Dir, "tiki", "XAUUSD", "2026-12-08.parquet"));
        Assert.Equal(200, day.Count);
        Assert.Equal(2649.818, day.Price[0], 9);                        // cena = bid
        Assert.Equal(1, day.Volume[0]);                                 // wolumen = 1 na tick
        Assert.Equal(0, day.Aggressor[0]);                              // bez agresora
        var m1 = new ChartDataService(t.Dir, Path.Combine(t.Dir, "cache")).LoadM1(inst);
        Assert.True(m1.Length > 30);

        // wznowienie: gotowy dzień i dni puste nie są pobierane drugi raz
        calls = 0;
        var r2 = await d.DownloadAsync(gold, Sat, Tue, t.Dir, todayUtc: Tue.AddDays(1));
        Assert.Equal(0, calls);
        Assert.Equal(["2026-12-08"], r2.Skipped);
        Assert.Equal(3, r2.Empty.Count);
    }

    [Fact]
    public async Task Wrong_Price_Scale_Stops_Without_Saving()
    {
        using var t = new TempData();
        var d = new Dukascopy((u, ct) => Task.FromResult<byte[]?>(Bi5));
        var r = await d.DownloadAsync(Dukascopy.Find("EURUSD")!, Tue, Tue, t.Dir, todayUtc: Tue.AddDays(3));
        Assert.False(r.Ok);
        Assert.Contains("price scale check failed", Assert.Single(r.Errors));
        Assert.Empty(r.Written);
        Assert.False(File.Exists(Path.Combine(t.Dir, "tiki", "EURUSD", "2026-12-08.parquet")));
    }

    [Fact]
    public async Task Cancel_Keeps_Finished_Days()
    {
        using var t = new TempData();
        using var cts = new CancellationTokenSource();
        var d = new Dukascopy((u, ct) =>
        {
            if (u.AbsolutePath.Contains("/2026/11/09/", StringComparison.Ordinal)) cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<byte[]?>(u.AbsolutePath.Contains("/11h_", StringComparison.Ordinal) ? Bi5 : []);
        });
        var r = await d.DownloadAsync(Dukascopy.Find("XAUUSD")!, Tue, Tue.AddDays(1), t.Dir, ct: cts.Token, todayUtc: Tue.AddDays(5));
        Assert.True(r.Cancelled);
        Assert.Equal(["2026-12-08"], r.Written);
        Assert.False(File.Exists(Path.Combine(t.Dir, "tiki", "XAUUSD", "2026-12-09.parquet")));
    }

    [Fact]
    public async Task Http_Fetcher_Retries_503_Treats_404_As_Empty_And_Sends_Generic_User_Agent()
    {
        var h = new Handler([HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK]);
        using var http = new HttpClient(h);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Dukascopy.UserAgent);
        var waits = new List<TimeSpan>();
        var f = Dukascopy.HttpFetcher(http, 5, (ts, ct) => { waits.Add(ts); return Task.CompletedTask; });
        var b = await f(new Uri("https://example.invalid/a"), default);
        Assert.Equal([1, 2, 3], b!);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], waits);
        Assert.Equal("VdReplay/1.0", h.Agents.Distinct().Single());

        Assert.Empty((await Dukascopy.HttpFetcher(new HttpClient(new Handler([HttpStatusCode.NotFound])))(new Uri("https://example.invalid/b"), default))!);
        var bad = Dukascopy.HttpFetcher(new HttpClient(new Handler([HttpStatusCode.Forbidden])), 5, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<HttpRequestException>(() => bad(new Uri("https://example.invalid/c"), default));
        var down = Dukascopy.HttpFetcher(new HttpClient(new Handler([HttpStatusCode.ServiceUnavailable])), 2, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<HttpRequestException>(() => down(new Uri("https://example.invalid/d"), default));
    }

    [Fact]
    public void Symbol_List_Is_Valid_For_The_Instrument_Catalog()
    {
        foreach (var s in Dukascopy.Symbols) Assert.Null(InstrumentCatalog.Validate(s.ToDef()));
        Assert.Equal(Dukascopy.Symbols.Count, Dukascopy.Symbols.Select(s => s.Name).Distinct().Count());
        Assert.Equal("USATECHIDXUSD", Dukascopy.Find("nas100")!.Feed);
    }

    private sealed class Handler(HttpStatusCode[] codes) : HttpMessageHandler
    {
        private int _i;
        public List<string> Agents { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Agents.Add(request.Headers.UserAgent.ToString());
            var c = codes[Math.Min(_i++, codes.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(c) { Content = new ByteArrayContent(c == HttpStatusCode.OK ? [1, 2, 3] : []) });
        }
    }

    private sealed class SyncProgress<T>(Action<T> a) : IProgress<T> { public void Report(T value) => a(value); }
}
