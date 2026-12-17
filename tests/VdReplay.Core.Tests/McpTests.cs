using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VdReplay.Core.Calendar;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Mcp;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>Atrapa aplikacji dla narzędzi MCP: syntetyczne M1 i ticki NQ, sesje w katalogu tymczasowym.</summary>
internal sealed class FakeVdrHost : IVdrHost
{
    public const long Day0 = 1_787_184_000L;           // 2026-08-20 00:00 UTC
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "vdr-mcp-test-" + Guid.NewGuid().ToString("N")[..8]);
    public string? OpenId;
    public long NowUs;
    public M1Bar[] Minutes = [];
    public Dictionary<string, TickDay> TickData = [];
    public MacroCalendar? Cal;
    public TradesExport? Live = null;
    public List<string> Calls = [];

    public VdrState State() => new(OpenId, OpenId is null ? null : "Test", OpenId is null ? 0 : NowUs, 10, false,
        [new VdrChart(1, "NQ", "5m", "ETH", false, true, Ind, Va, true), new VdrChart(2, "NQ", "TPO", "ETH", true, false)]);
    public IndicatorSettings Ind = new() { Volume = true, Delta = true, Cvd = true, CvdMa = true, CvdMaPeriod = 3 };
    public VaSettings Va = NewVa();
    private static VaSettings NewVa() { var v = new VaSettings(); v.Vwaps[0].Enabled = true; v.Vwaps[0].Unit = VaUnit.Days; v.Vwaps[0].Value = 1; v.Left.Enabled = true; return v; }
    public long FirstTickSec(Instrument inst) => 0;
    public TradesExport? OpenExport() => OpenId is null ? null : Live;
    public M1Bar[]? M1(Instrument inst) => inst.UiName == "MNQ" ? Minutes : null;
    public TickDay? Ticks(Instrument inst, string utcDay) => TickData.TryGetValue(utcDay, out var t) ? t : null;
    public MacroCalendar? Calendar() => Cal;
    public (byte[] Data, string Mime)? Image(string path) => ([1, 2, 3], "image/jpeg");
    public Task<string?> SetNote(string? tradeId, string text, bool replace) { Calls.Add($"note:{tradeId ?? "session"}:{(replace ? "replace" : "append")}:{text}"); return Task.FromResult<string?>(null); }
    public Task<string?> Draw(VdrDrawing d) { Calls.Add($"draw:{d.Type}:{d.Symbol}:{d.Price.ToString(System.Globalization.CultureInfo.InvariantCulture)}"); return Task.FromResult<string?>(null); }
    public Task<int> ClearAiDrawings(string? symbol) { Calls.Add("clear"); return Task.FromResult(2); }
    public Task<string> Replay(string action, long? targetSec, double? speed) { Calls.Add("replay:" + action); return Task.FromResult("ok " + action); }

    // własne wskaźniki (e6h): wykres 1 = Ind
    public VdReplay.Core.Custom.CustomCatalog? Cat;
    VdReplay.Core.Custom.CustomCatalog? IVdrHost.Custom => Cat;
    public VdReplay.Core.Depth.DepthStore? DepthData;
    VdReplay.Core.Depth.DepthStore? IVdrHost.Depth => DepthData;
    public Task<string> AddCustomIndicator(string name, int? chart, IReadOnlyDictionary<string, string> inputs)
    {
        if (chart is not (null or 1)) throw new McpToolException("No chart " + chart);
        var id = VdReplay.Core.Custom.CustomCatalog.Id(name);
        Ind.Add(id);
        foreach (var (k, v) in inputs) Ind.CustomState(id)!.Inputs[k] = v;
        Calls.Add("add:" + name);
        return Task.FromResult("Added " + name);
    }
    public Task<string> RemoveCustomIndicator(string name, int? chart) { Ind.Remove(VdReplay.Core.Custom.CustomCatalog.Id(name)); Calls.Add("remove:" + name); return Task.FromResult("Removed " + name); }

    /// <summary>Minuty od 2026-08-20 00:00 UTC przez 2 dni: cena rośnie o 1 pkt na minutę, kupno 3 / sprzedaż 1.</summary>
    public static M1Bar[] Synthetic(int minutes = 2 * 1440)
    {
        var res = new M1Bar[minutes];
        for (var i = 0; i < minutes; i++)
        {
            double p = 20000 + i;
            res[i] = new M1Bar { Time = Day0 + i * 60L, Open = p, High = p + 0.75, Low = p - 0.25, Close = p + 0.5, Volume = 4, Buy = 3, Sell = 1 };
        }
        return res;
    }

    /// <summary>Ticki: co 10 s, cena = 20000 + minuta, naprzemiennie kupno (2 kontrakty) i sprzedaż (1).</summary>
    public static TickDay TicksOf(long daySec)
    {
        var n = 8640;
        var t = new long[n]; var p = new double[n]; var v = new long[n]; var a = new byte[n];
        for (var i = 0; i < n; i++)
        {
            var s = daySec + i * 10L;
            t[i] = s * 1_000_000L; p[i] = 20000 + (s - Day0) / 60; v[i] = i % 2 == 0 ? 2 : 1; a[i] = i % 2 == 0 ? TickDay.AggrBuy : TickDay.AggrSell;
        }
        return new TickDay(t, p, v, a, n);
    }

    public FakeVdrHost()
    {
        Minutes = Synthetic();
        TickData["2026-08-20"] = TicksOf(Day0);
        TickData["2026-08-21"] = TicksOf(Day0 + 86400);
    }

    public SessionInfo AddSession(string name, long cursorUs, params TradeRow[] trades)
    {
        var store = new SessionStore(DataDir);
        var s = store.Create(name, "NQ", cursorUs - 3_600_000_000L, ChartInterval.M5, SessionMode.Eth);
        s.CursorUs = cursorUs; store.Save(s);
        var ex = new TradesExport { Format = SimStore.TradesFormat, Session = new() { Id = s.Id, Name = name, Note = "session note " + name }, Trades = [.. trades] };
        File.WriteAllText(Path.Combine(store.Root, s.Id, SimStore.TradesFile), JsonSerializer.Serialize(ex, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        return s;
    }
}

public class McpProtocolTests
{
    private static McpProtocol Proto(FakeVdrHost h, McpSettings? s = null)
    {
        s ??= new McpSettings();
        return new McpProtocol(VdrTools.All(h), s.Allows, VdrTools.Instructions);
    }

    private static async Task<JsonObject> Call(McpProtocol p, string method, JsonObject? prms = null, int id = 1) =>
        (JsonObject)(await p.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = prms }, default))!;

    private static async Task<JsonObject> Tool(McpProtocol p, string name, JsonObject? args = null) =>
        (JsonObject)(await Call(p, "tools/call", new JsonObject { ["name"] = name, ["arguments"] = args ?? [] }))["result"]!;

    private static string Text(JsonObject r) => r["content"]![0]!["text"]!.GetValue<string>();
    private static bool IsErr(JsonObject r) => r["isError"]!.GetValue<bool>();

    [Fact]
    public async Task Initialize_negotiates_version_and_says_no_orders()
    {
        var p = Proto(new FakeVdrHost());
        string? client = null;
        p.ClientInitialized += n => client = n;
        var r = (await Call(p, "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["clientInfo"] = new JsonObject { ["name"] = "claude-code" } }))["result"]!;
        Assert.Equal("2025-06-18", r["protocolVersion"]!.GetValue<string>());
        Assert.Equal("vd-replay", r["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Contains("NO order tools", r["instructions"]!.GetValue<string>());
        Assert.Equal("claude-code", client);
        var old = (await Call(p, "initialize", new JsonObject { ["protocolVersion"] = "1999-01-01" }))["result"]!;
        Assert.Equal(McpProtocol.Versions[0], old["protocolVersion"]!.GetValue<string>());
        Assert.Null(await p.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, default));
        Assert.Equal(McpProtocol.MethodNotFound, (await Call(p, "nope"))["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Tools_list_has_all_vdr_tools_and_none_for_orders()
    {
        var tools = (JsonArray)(await Call(Proto(new FakeVdrHost()), "tools/list"))["result"]!["tools"]!;
        var names = tools.Select(t => t!["name"]!.GetValue<string>()).ToList();
        string[] expected = ["vdr_status", "vdr_sessions", "vdr_trades", "vdr_screenshot", "vdr_notes", "vdr_bars", "vdr_footprint", "vdr_profile", "vdr_ticks", "vdr_depth",
            "vdr_levels", "vdr_indicators", "vdr_indicator_values", "vdr_calendar", "vdr_set_note", "vdr_draw", "vdr_clear_ai_drawings", "vdr_replay",
            "vdr_indicator_api", "vdr_indicator_list_custom", "vdr_indicator_get_code", "vdr_indicator_create", "vdr_indicator_update", "vdr_indicator_add_to_chart", "vdr_indicator_remove",
            "vdr_data_format", "vdr_instrument_add", "vdr_data_import", "vdr_dukascopy_fetch"];
        Assert.Equal(expected.Order(), names.Order());
        Assert.DoesNotContain(names, n => n.Contains("order") || n.Contains("buy") || n.Contains("sell") || n.Contains("close") || n.Contains("position"));
        Assert.All(tools, t => Assert.Equal("object", t!["inputSchema"]!["type"]!.GetValue<string>()));
        Assert.Contains("Currently OFF", tools.First(t => t!["name"]!.GetValue<string>() == "vdr_set_note")!["description"]!.GetValue<string>());
    }

    [Fact]
    public async Task Write_and_control_tools_are_blocked_until_switched_on()
    {
        var h = new FakeVdrHost { OpenId = "x", NowUs = FakeVdrHost.Day0 * 1_000_000L };
        var s = new McpSettings();
        var p = Proto(h, s);
        var r = await Tool(p, "vdr_set_note", new JsonObject { ["trade_id"] = "t1", ["text"] = "hi" });
        Assert.True(IsErr(r)); Assert.Contains("Allow AI to write", Text(r));
        r = await Tool(p, "vdr_replay", new JsonObject { ["action"] = "play" });
        Assert.True(IsErr(r)); Assert.Contains("control the replay", Text(r));
        Assert.Empty(h.Calls);
        s.AllowWrite = true; s.AllowControl = true;
        Assert.False(IsErr(await Tool(p, "vdr_set_note", new JsonObject { ["trade_id"] = "t1", ["text"] = "hi" })));
        Assert.False(IsErr(await Tool(p, "vdr_set_note", new JsonObject { ["session"] = true, ["text"] = "s", ["mode"] = "replace" })));
        Assert.False(IsErr(await Tool(p, "vdr_draw", new JsonObject { ["type"] = "hline", ["price"] = 20100.25 })));
        Assert.True(IsErr(await Tool(p, "vdr_draw", new JsonObject { ["type"] = "rect", ["price"] = 1 })));
        Assert.Contains("2", Text(await Tool(p, "vdr_clear_ai_drawings")));
        Assert.False(IsErr(await Tool(p, "vdr_replay", new JsonObject { ["action"] = "pause" })));
        Assert.True(IsErr(await Tool(p, "vdr_replay", new JsonObject { ["action"] = "buy" })));
        Assert.Equal(["note:t1:append:hi", "note:session:replace:s", "draw:hline:MNQ:20100.25", "clear", "replay:pause"], h.Calls);
    }

    [Fact]
    public async Task Status_returns_prop_mode_state()
    {
        var h = new FakeVdrHost { OpenId = "s1", NowUs = (FakeVdrHost.Day0 + 15 * 3600) * 1_000_000L };
        var p = Proto(h);
        Assert.Null(JsonNode.Parse(Text(await Tool(p, "vdr_status")))!["prop"]);   // tryb wyłączony
        var b = new SimBroker(VdReplay.Core.Trading.Contracts.Get, 50_000);
        b.StartProp(new VdReplay.Core.Trading.Prop.PropRules { MaxLoss = 2000, Drawdown = VdReplay.Core.Trading.Prop.DrawdownKind.EodTrailing, DailyLossLimit = 500 });
        b.SetMark("NQ", 20_000, h.NowUs);
        b.OnTick("NQ", h.NowUs, 20_000);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick("NQ", h.NowUs + 1_000_000, 19_975);              // -500 = dzienny limit
        h.Live = SimStore.Export(new SimAccount(), b, "s1", "Test");
        var prop = JsonNode.Parse(Text(await Tool(p, "vdr_status")))!["prop"]!;
        Assert.Equal("locked", prop["status"]!.GetValue<string>());
        Assert.Equal("EodTrailing", prop["rules"]!["drawdown"]!.GetValue<string>());
        Assert.Equal(48_000, prop["floor"]!.GetValue<double>());
        Assert.Contains(prop["events"]!.AsArray(), e => e!["kind"]!.GetValue<string>() == "dailyLimit");
    }

    [Fact]
    public async Task Status_sessions_trades_notes_and_screenshot_access()
    {
        var h = new FakeVdrHost();
        var now = (FakeVdrHost.Day0 + 15 * 3600) * 1_000_000L;
        var shot = new ShotRef { File = "shots/t1_e1_entry_w0.png", Kind = "entry" };
        var other = h.AddSession("Old", now, new TradeRow { Id = "t1-1", TradeId = "t1", Symbol = "MNQ", Side = "long", Note = "good trade", Shots = [shot] });
        Directory.CreateDirectory(Path.Combine(h.DataDir, "sessions", other.Id, "shots"));
        File.WriteAllBytes(Path.Combine(h.DataDir, "sessions", other.Id, "shots", "t1_e1_entry_w0.png"), [9]);
        File.WriteAllText(Path.Combine(h.DataDir, "sessions", other.Id, "secret.txt"), "x");
        var p = Proto(h);

        var st = JsonNode.Parse(Text(await Tool(p, "vdr_status")))!;
        Assert.Null(st["session"]); Assert.Contains("No session is open", st["note"]!.GetValue<string>());
        var ss = JsonNode.Parse(Text(await Tool(p, "vdr_sessions")))!["sessions"]!.AsArray();
        Assert.Single(ss); Assert.Equal(1, ss[0]!["trades"]!.GetValue<int>());
        Assert.True(IsErr(await Tool(p, "vdr_trades")));   // brak otwartej sesji i bez session_id
        var tr = JsonNode.Parse(Text(await Tool(p, "vdr_trades", new JsonObject { ["session_id"] = other.Id })))!;
        Assert.Equal("good trade", tr["trades"]![0]!["note"]!.GetValue<string>());
        var notes = JsonNode.Parse(Text(await Tool(p, "vdr_notes", new JsonObject { ["session_id"] = other.Id })))!;
        Assert.Equal("session note Old", notes["session"]!["note"]!.GetValue<string>());

        var img = await Tool(p, "vdr_screenshot", new JsonObject { ["session_id"] = other.Id, ["file"] = "shots/t1_e1_entry_w0.png" });
        Assert.False(IsErr(img));
        Assert.Equal("image", img["content"]![1]!["type"]!.GetValue<string>());
        Assert.Equal("image/jpeg", img["content"]![1]!["mimeType"]!.GetValue<string>());
        foreach (var bad in new[] { "secret.txt", "shots/../secret.txt", "../../settings.json", "shots/unknown.png", "C:/Windows/win.ini" })
            Assert.True(IsErr(await Tool(p, "vdr_screenshot", new JsonObject { ["session_id"] = other.Id, ["file"] = bad })), bad);
        Assert.True(IsErr(await Tool(p, "vdr_trades", new JsonObject { ["session_id"] = "..\\..\\x" })));
    }
}

/// <summary>Zero przecieku przyszłości: wynik narzędzi nie zależy od danych po czasie replaya.</summary>
public class McpLeakTests
{
    private const long D0 = FakeVdrHost.Day0;
    private static readonly long Now = (D0 + 14 * 3600 + 37 * 60 + 25) * 1_000_000L;   // 20.08 14:37:25 UTC

    private static McpProtocol Proto(IVdrHost h) => new(VdrTools.All(h), _ => true, VdrTools.Instructions);

    private static async Task<string> Tool(McpProtocol p, string name, JsonObject args)
    {
        var r = (JsonObject)(await p.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = name, ["arguments"] = args } }, default))!["result"]!;
        Assert.False(r["isError"]!.GetValue<bool>(), r["content"]![0]!["text"]!.GetValue<string>());
        return r["content"]![0]!["text"]!.GetValue<string>();
    }

    /// <summary>Ten sam host, ale wszystko po „teraz” zamienione na absurdalne wartości.</summary>
    private static FakeVdrHost Poisoned(FakeVdrHost h)
    {
        var cut = Now / 1_000_000L;
        var m = h.Minutes.ToArray();
        for (var i = 0; i < m.Length; i++) if (m[i].Time + 60 > cut) { m[i].High = 99999; m[i].Low = 1; m[i].Close = 50000; m[i].Volume = 777777; m[i].Buy = 777777; }
        var p = new FakeVdrHost { OpenId = h.OpenId, NowUs = h.NowUs, Minutes = m, Cal = h.Cal };
        foreach (var (k, td) in h.TickData)
        {
            var price = td.Price.ToArray(); var vol = td.Volume.ToArray();
            for (var i = 0; i < td.Count; i++) if (td.TimeUs[i] > Now) { price[i] = 99999; vol[i] = 5000; }
            p.TickData[k] = new TickDay(td.TimeUs, price, vol, td.Aggressor, td.Count);
        }
        return p;
    }

    public static IEnumerable<object[]> Calls() =>
    [
        ["vdr_bars", """{"interval":"5m","count":50}"""],
        ["vdr_bars", """{"interval":"1h","from":"2026-08-20T10:00:00Z","to":"2026-08-21T10:00:00Z"}"""],
        ["vdr_bars", """{"interval":"1D","count":5}"""],
        ["vdr_footprint", """{"from":"2026-08-20T14:00:00Z","to":"2026-08-20T16:00:00Z","interval":"5m"}"""],
        ["vdr_profile", """{"from":"2026-08-20T13:30:00Z","to":"2026-08-21T13:00:00Z"}"""],
        ["vdr_ticks", """{"from":"2026-08-20T14:36:00Z","to":"2026-08-20T23:00:00Z","limit":5000}"""],
        ["vdr_levels", "{}"],
        ["vdr_indicator_values", """{"indicator_id":"delta","count":30}"""],
        ["vdr_indicator_values", """{"indicator_id":"cvd","count":30}"""],
        ["vdr_indicator_values", """{"indicator_id":"volume","count":30}"""],
        ["vdr_indicator_values", """{"indicator_id":"vwap1","from":"2026-08-20T12:00:00Z","to":"2026-08-21T12:00:00Z"}"""],
        ["vdr_indicators", "{}"],
    ];

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task Market_tools_do_not_depend_on_data_after_replay_time(string tool, string args)
    {
        var h = new FakeVdrHost { OpenId = "open", NowUs = Now };
        var a = await Tool(Proto(h), tool, JsonNode.Parse(args)!.AsObject());
        var b = await Tool(Proto(Poisoned(h)), tool, JsonNode.Parse(args)!.AsObject());
        Assert.Equal(a, b);
        Assert.DoesNotContain("99999", a);
        Assert.DoesNotContain("777777", a);
    }

    [Fact]
    public void Bars_end_before_replay_time_and_mark_forming()
    {
        var m1 = FakeVdrHost.Synthetic();
        var bars = McpMarket.Bars(m1, Now, ChartInterval.M5, SessionMode.Eth, Instrument.Nq, 20);
        Assert.Equal(20, bars.Count);
        var last = bars[^1];
        Assert.Equal("2026-08-20T14:35:00Z", last.T);           // świeca 14:35–14:40 trwa
        Assert.True(last.Forming);
        Assert.Equal(20000 + 14 * 60 + 36 + 0.5, last.C);       // ostatnia zamknięta minuta 14:36 (14:37 jeszcze trwa)
        Assert.Equal(2 * 2, last.Delta);                          // dwie minuty po (3 − 1)
        Assert.Null(bars[^2].Forming);
        Assert.Equal(5 * 2, bars[^2].Delta);
    }

    [Fact]
    public void Ticks_footprint_profile_stop_at_replay_time()
    {
        var days = new[] { FakeVdrHost.TicksOf(D0) };
        var from = D0 + 14 * 3600;
        var page = McpMarket.Ticks(days, from, from + 7200, Now, 5000);
        Assert.False(page.Truncated);
        Assert.Equal("2026-08-20T14:37:20.000000Z", page.Ticks[^1].T);
        Assert.Equal(37 * 6 + 3, page.Count);
        var fp = McpMarket.Footprint(days, from, from + 7200, Now, ChartInterval.M5, 0.25);
        Assert.Equal("2026-08-20T14:35:00Z", fp.Candles[^1].T);
        Assert.Equal(16, fp.Candles[^1].Buy);    // 14:35:00–14:37:20 = 15 ticków: 8 kupna po 2 i 7 sprzedaży po 1
        Assert.Equal(7, fp.Candles[^1].Sell);
        var pr = McpMarket.Profile(days, from, from + 7200, Now, 0.25);
        Assert.Equal(20000 + 14 * 60 + 37, pr.Rows![0].P);       // najwyższa cena = minuta 14:37
        var page2 = McpMarket.Ticks(days, from, from + 7200, Now, 10);
        Assert.True(page2.Truncated);
        Assert.Equal("2026-08-20T14:01:40.000000Z", page2.NextFrom);
    }

    [Fact]
    public void Profile_value_area_around_poc()
    {
        var lv = new SortedDictionary<long, (long V, long B, long S)> { [1] = (5, 0, 0), [2] = (10, 0, 0), [3] = (50, 0, 0), [4] = (20, 0, 0), [5] = (15, 0, 0) };
        var p = McpMarket.ProfileOf(lv, 1, 70, false);
        Assert.Equal(3, p.Poc);
        Assert.True(p.Val <= 3 && p.Vah >= 3);
        Assert.Equal(4, p.Vah); Assert.Equal(3, p.Val);   // POC 50 + wyższy sąsiad 20 = 70 = 70 % ze 100
    }

    [Fact]
    public async Task Indicators_list_and_values()
    {
        var h = new FakeVdrHost { OpenId = "open", NowUs = Now };
        var p = Proto(h);
        var list = JsonNode.Parse(await Tool(p, "vdr_indicators", new JsonObject()))!["charts"]!.AsArray();
        var ids = list[0]!["indicators"]!.AsArray().Select(i => i!["id"]!.GetValue<string>()).ToList();
        Assert.Equal(["volume", "delta", "cvd", "vwap1", "va_left", "footprint"], ids);
        Assert.Contains("vdr_profile", list[0]!["indicators"]![4]!["note"]!.GetValue<string>());
        Assert.Equal("tpo", list[1]!["indicators"]![0]!["id"]!.GetValue<string>());

        var d = JsonNode.Parse(await Tool(p, "vdr_indicator_values", new JsonObject { ["indicator_id"] = "delta", ["count"] = 3 }))!["rows"]!.AsArray();
        Assert.Equal(3, d.Count);
        Assert.Equal("2026-08-20T14:35:00Z", d[^1]!["t"]!.GetValue<string>());
        Assert.True(d[^1]!["forming"]!.GetValue<bool>());
        Assert.Equal(4, d[^1]!["values"]!["delta"]!.GetValue<double>());       // 2 zamknięte minuty po (3 − 1)
        Assert.Equal(10, d[^2]!["values"]!["delta"]!.GetValue<double>());
        var cvd = JsonNode.Parse(await Tool(p, "vdr_indicator_values", new JsonObject { ["indicator_id"] = "cvd", ["count"] = 2 }))!["rows"]!.AsArray();
        Assert.NotNull(cvd[^1]!["values"]!["cvd_ma"]);
        var vw = JsonNode.Parse(await Tool(p, "vdr_indicator_values", new JsonObject { ["indicator_id"] = "vwap1", ["count"] = 1 }))!["rows"]!.AsArray();
        Assert.NotNull(vw[0]!["values"]!["vwap"]);
        Assert.NotNull(vw[0]!["values"]!["upper_1"]);
        var r = (JsonObject)(await p.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "vdr_indicator_values", ["arguments"] = new JsonObject { ["indicator_id"] = "va_left" } } }, default))!["result"]!;
        Assert.True(r["isError"]!.GetValue<bool>());
        Assert.Contains("visual only", r["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Calendar_hides_actual_before_release()
    {
        var cal = new MacroCalendar([
            new MacroEvent { Id = "a", UtcSec = D0 + 12 * 3600 + 30 * 60, Title = "CPI", Importance = 1, Actual = 3.1, Forecast = 3.0, Previous = 2.9, Unit = "%" },
            new MacroEvent { Id = "b", UtcSec = D0 + 18 * 3600, Title = "FOMC", Importance = 1, Actual = 5.5, Forecast = 5.25 },
        ]);
        var rows = McpMarket.Calendar(cal, D0, D0 + 86400, Now, -1);
        Assert.True(rows[0].Published); Assert.NotNull(rows[0].Actual);
        Assert.False(rows[1].Published); Assert.Null(rows[1].Actual); Assert.NotNull(rows[1].Forecast);
        Assert.DoesNotContain("5.5", JsonSerializer.Serialize(rows[1]));
    }

    [Fact]
    public void Levels_overnight_and_previous_rth()
    {
        var m1 = FakeVdrHost.Synthetic();
        var lv = McpMarket.Levels(m1, (D0 + 86400 + 15 * 3600) * 1_000_000L, Instrument.Nq);   // 21.08 11:00 NY, po otwarciu RTH
        var onHigh = lv.Single(l => l.Key == "OnHigh").Price;
        // ON 21.08 = od 20.08 18:00 NY (22:00 UTC) do 21.08 9:30 NY (13:30 UTC): najwyższa minuta 13:29 UTC 21.08
        Assert.Equal(20000 + 1440 + 13 * 60 + 29 + 0.75, onHigh);
        Assert.Contains(lv, l => l.Key == "RthPrevDayHigh");
        var prev = McpMarket.PreviousRth(m1, (D0 + 86400 + 15 * 3600) * 1_000_000L, Instrument.Nq);
        Assert.Equal(D0 + 13 * 3600 + 30 * 60, prev!.Value.From);   // 20.08 9:30 NY
        Assert.Equal(D0 + 20 * 3600 - 1, prev.Value.To);
    }

    [Fact]
    public void Time_arguments_utc_offset_poland_and_epoch()
    {
        Assert.Equal(D0 + 3600, McpMarket.ParseTime("2026-08-20T01:00:00Z", "t"));
        Assert.Equal(D0 + 3600, McpMarket.ParseTime("2026-08-20T03:00:00+02:00", "t"));
        Assert.Equal(D0 + 3600, McpMarket.ParseTime("2026-08-20 03:00", "t"));   // bez strefy = Polska (CEST)
        Assert.Equal(D0, McpMarket.ParseTime(D0.ToString(), "t"));
        Assert.Throws<McpToolException>(() => McpMarket.ParseTime("yesterday", "t"));
        Assert.Throws<McpToolException>(() => McpMarket.TickDays(D0, D0 + 3 * 86400));
    }

    [Fact]
    public async Task After_session_rules()
    {
        var h = new FakeVdrHost();
        var otherCursor = (D0 + 10 * 3600) * 1_000_000L;
        var other = h.AddSession("Other", otherCursor, new TradeRow { Id = "t1-1", TradeId = "t1", Symbol = "MNQ" });
        var p = Proto(h);
        async Task<JsonObject> Raw(string args) => (JsonObject)(await p.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "vdr_bars", ["arguments"] = JsonNode.Parse(args) } }, default))!["result"]!;

        // bez otwartej sesji: tylko after_session z zamkniętym trade'em innej sesji
        Assert.True((await Raw("""{"interval":"1h","count":3}""")).AsObject()["isError"]!.GetValue<bool>());
        Assert.True((await Raw($$"""{"after_session":true,"session_id":"{{other.Id}}"}""")).AsObject()["isError"]!.GetValue<bool>());
        Assert.True((await Raw($$"""{"after_session":true,"session_id":"{{other.Id}}","trade_id":"nope"}""")).AsObject()["isError"]!.GetValue<bool>());
        var ok = await Raw($$"""{"interval":"1h","count":3,"after_session":true,"session_id":"{{other.Id}}","trade_id":"t1"}""");
        Assert.False(ok["isError"]!.GetValue<bool>());
        var bars = JsonNode.Parse(ok["content"]![0]!["text"]!.GetValue<string>())!["bars"]!.AsArray();
        Assert.Equal("2026-08-21T23:00:00Z", bars[^1]!["t"]!.GetValue<string>());   // po fakcie: do końca danych

        // otwarta sesja: after_session nie przekracza jej czasu replaya i nie działa dla niej samej
        h.OpenId = "open"; h.NowUs = (D0 + 12 * 3600) * 1_000_000L;
        var capped = await Raw($$"""{"interval":"1h","count":3,"after_session":true,"session_id":"{{other.Id}}","trade_id":"t1"}""");
        Assert.Equal("2026-08-20T11:00:00Z", JsonNode.Parse(capped["content"]![0]!["text"]!.GetValue<string>())!["bars"]!.AsArray()[^1]!["t"]!.GetValue<string>());
        Assert.True((await Raw("""{"after_session":true,"session_id":"open","trade_id":"t1"}""")).AsObject()["isError"]!.GetValue<bool>());
    }
}

/// <summary>Test integracyjny: prawdziwy serwer HTTP na losowym porcie, klient → initialize → tools/list → tools/call.</summary>
public class McpServerTests
{
    private static StringContent Rpc(string method, JsonObject? prms = null, int? id = 1)
    {
        var o = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (id is not null) o["id"] = id;
        if (prms is not null) o["params"] = prms;
        return new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json");
    }

    [Fact]
    public async Task Http_client_initialize_list_call()
    {
        var h = new FakeVdrHost { OpenId = "open", NowUs = (FakeVdrHost.Day0 + 14 * 3600) * 1_000_000L };
        var settings = new McpSettings();
        var token = settings.EnsureToken();
        using var server = new McpServer(new McpProtocol(VdrTools.All(h), settings.Allows, VdrTools.Instructions), 0, token);
        server.Start();
        Assert.True(server.Port > 0);
        Assert.StartsWith("http://127.0.0.1:", server.Url());
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        var url = server.Url();

        var init = await http.PostAsync(url, Rpc("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "test-client", ["version"] = "1" } }));
        Assert.Equal(HttpStatusCode.OK, init.StatusCode);
        Assert.Equal("application/json", init.Content.Headers.ContentType!.MediaType);
        Assert.True(init.Headers.Contains("Mcp-Session-Id"));
        var initBody = JsonNode.Parse(await init.Content.ReadAsStringAsync())!;
        Assert.Equal("2025-06-18", initBody["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal("test-client", server.ClientName);

        var note = await http.PostAsync(url, Rpc("notifications/initialized", id: null));
        Assert.Equal(HttpStatusCode.Accepted, note.StatusCode);

        var list = JsonNode.Parse(await (await http.PostAsync(url, Rpc("tools/list", id: 2))).Content.ReadAsStringAsync())!;
        Assert.Equal(29, list["result"]!["tools"]!.AsArray().Count);

        var call = JsonNode.Parse(await (await http.PostAsync(url, Rpc("tools/call", new JsonObject { ["name"] = "vdr_bars", ["arguments"] = new JsonObject { ["interval"] = "15m", ["count"] = 4 } }, 3))).Content.ReadAsStringAsync())!;
        var bars = JsonNode.Parse(call["result"]!["content"]![0]!["text"]!.GetValue<string>())!["bars"]!.AsArray();
        Assert.Equal(4, bars.Count);
        Assert.Equal("2026-08-20T13:45:00Z", bars[^1]!["t"]!.GetValue<string>());

        // nagłówek Authorization zamiast tokenu w ścieżce
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}/mcp") { Content = Rpc("ping", id: 4) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(req)).StatusCode);

        // zły token, brak tokenu, obca strona (Origin), GET
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync($"http://127.0.0.1:{server.Port}/mcp/wrong", Rpc("ping"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync($"http://127.0.0.1:{server.Port}/mcp", Rpc("ping"))).StatusCode);
        using var evil = new HttpRequestMessage(HttpMethod.Post, url) { Content = Rpc("ping") };
        evil.Headers.Add("Origin", "https://evil.example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(evil)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.GetAsync(url)).StatusCode);
        var parse = await http.PostAsync(url, new StringContent("{not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, parse.StatusCode);

        server.Dispose();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => new HttpClient().PostAsync(url, Rpc("ping")));
    }

    [Theory]
    [InlineData("http://127.0.0.1:47615", true)]
    [InlineData("http://localhost:3000", true)]
    [InlineData("127.0.0.1:47615", true)]
    [InlineData("[::1]:47615", true)]
    [InlineData("https://evil.example.com", false)]
    [InlineData("http://127.0.0.1.evil.com", false)]
    [InlineData("null", false)]
    public void Local_origin_and_host(string v, bool ok) => Assert.Equal(ok, McpServer.LocalHeader(v, allowNull: false));

    [Fact]
    public void Settings_default_off_and_token()
    {
        var s = new VdReplay.Core.Ai.AiSettings();
        Assert.False(s.Mcp.On); Assert.False(s.Mcp.AllowWrite); Assert.False(s.Mcp.AllowControl);
        Assert.Equal(McpSettings.DefaultPort, s.Mcp.SafePort);
        var t = s.Mcp.EnsureToken();
        Assert.Equal(32, t.Length);
        Assert.Equal(t, s.Mcp.EnsureToken());
        Assert.NotEqual(t, McpSettings.NewToken());
        s.Mcp.Port = 80; Assert.Equal(McpSettings.DefaultPort, s.Mcp.SafePort);
        var c = s.Clone(); c.Mcp.On = true; Assert.False(s.Mcp.On);
    }
}
