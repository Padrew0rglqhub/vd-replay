using System.Text.Json.Nodes;
using VdReplay.Core.Calendar;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Mcp;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>Atrapa apki dla narzędzi danych (e7f): katalog &lt;data&gt; tymczasowy, zapis wywołań.</summary>
internal sealed class DataVdrHost(string dataDir) : IVdrHost
{
    public string DataDir { get; } = dataDir;
    public List<string> Calls { get; } = [];
    public string Symbol = "MNQ";
    public VdrState State() => new(null, null, 0, 10, false, [new VdrChart(1, Symbol, "5m", "ETH", false, true)]);
    public TradesExport? OpenExport() => null;
    public M1Bar[]? M1(Instrument inst) => null;
    public long FirstTickSec(Instrument inst) => 0;
    public TickDay? Ticks(Instrument inst, string utcDay) => null;
    public MacroCalendar? Calendar() => null;
    public (byte[] Data, string Mime)? Image(string path) => null;
    public Task<string?> SetNote(string? tradeId, string text, bool replace) => Task.FromResult<string?>(null);
    public Task<string?> Draw(VdrDrawing d) => Task.FromResult<string?>(null);
    public Task<int> ClearAiDrawings(string? symbol) => Task.FromResult(0);
    public Task<string> Replay(string action, long? targetSec, double? speed) => Task.FromResult("");
    public string? ArchiveRoot => DataDir;
    public void DataAdded(string instrument) => Calls.Add("added:" + instrument);
    public Task<string> StartDukascopy(DukaSymbol symbol, DateOnly from, DateOnly to) { Calls.Add($"duka:{symbol.Feed}:{from:yyyy-MM-dd}:{to:yyyy-MM-dd}"); return Task.FromResult("started"); }
    public object? DataJob => Calls.Any(c => c.StartsWith("duka:", StringComparison.Ordinal)) ? new { running = true } : null;
}

[Collection("instruments")]
public class McpDataTests
{
    private static McpProtocol Proto(IVdrHost h, bool write) =>
        new(VdrTools.All(h), new McpSettings { AllowWrite = write }.Allows, VdrTools.Instructions);

    private static async Task<JsonObject> Tool(McpProtocol p, string name, JsonObject? args = null) =>
        (JsonObject)(await p.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = name, ["arguments"] = args ?? [] } }, default))!["result"]!;

    private static string Text(JsonObject r) => r["content"]![0]!["text"]!.GetValue<string>();
    private static bool IsErr(JsonObject r) => r["isError"]?.GetValue<bool>() == true;
    private static JsonNode Json(JsonObject r) => JsonNode.Parse(Text(r))!;

    [Fact]
    public async Task Format_Is_Readable_Without_Write_And_Full_Doc_Is_Embedded()
    {
        using var t = new TempData();
        var p = Proto(new DataVdrHost(t.Dir), write: false);
        var r = await Tool(p, "vdr_data_format");
        Assert.False(IsErr(r));
        Assert.Contains("czas", Json(r)["summary"]!.GetValue<string>());
        var full = Text(await Tool(p, "vdr_data_format", new JsonObject { ["full"] = true }));
        Assert.Contains("# Format danych rynku", full);
        Assert.Contains("DEPTH-FORMAT.md", full);
    }

    [Fact]
    public async Task Write_Tools_Need_The_Write_Switch()
    {
        using var t = new TempData();
        var p = Proto(new DataVdrHost(t.Dir), write: false);
        foreach (var n in new[] { "vdr_instrument_add", "vdr_data_import", "vdr_dukascopy_fetch" })
        {
            var r = await Tool(p, n, new JsonObject { ["name"] = "X1", ["tick_size"] = 1, ["point_value"] = 1 });
            Assert.True(IsErr(r));
            Assert.Contains("Writing is switched off", Text(r));
        }
        Assert.False(Directory.Exists(InstrumentCatalog.Dir(t.Dir)));
    }

    [Fact]
    public async Task Instrument_Add_Validates_And_Shows_In_Status()
    {
        using var t = new TempData();
        var h = new DataVdrHost(t.Dir);
        var p = Proto(h, write: true);
        var bad = await Tool(p, "vdr_instrument_add", new JsonObject { ["name"] = "ES", ["tick_size"] = 0.25, ["point_value"] = 50 });
        Assert.True(IsErr(bad));
        Assert.Contains("built-in", Text(bad));
        Assert.Contains("tickSize", Text(await Tool(p, "vdr_instrument_add", new JsonObject { ["name"] = "X1", ["tick_size"] = -1, ["point_value"] = 1 })));

        var ok = await Tool(p, "vdr_instrument_add", new JsonObject { ["name"] = "XAUUSD", ["tick_size"] = 0.01, ["point_value"] = 100, ["data_kind"] = "quotes", ["all_day"] = true });
        Assert.False(IsErr(ok), Text(ok));
        Assert.Equal("quotes", Json(ok)["dataKind"]!.GetValue<string>());
        Assert.Contains("added:XAUUSD", h.Calls);
        Assert.True(IsErr(await Tool(p, "vdr_instrument_add", new JsonObject { ["name"] = "XAUUSD", ["tick_size"] = 0.01, ["point_value"] = 100 })));   // istnieje → replace

        var st = Json(await Tool(p, "vdr_status"))["instruments"]!.AsArray();
        var x = st.Single(i => i!["name"]!.GetValue<string>() == "XAUUSD")!;
        Assert.Equal("quotes", x["dataKind"]!.GetValue<string>());
        Assert.False(x["builtIn"]!.GetValue<bool>());
        Assert.True(st.Single(i => i!["name"]!.GetValue<string>() == "MNQ")!["builtIn"]!.GetValue<bool>());

        // footprint na kwotowaniach: czytelny błąd zamiast pustych komórek
        h.Symbol = "XAUUSD";
        var fp = await Tool(p, "vdr_footprint", new JsonObject { ["symbol"] = "XAUUSD", ["from"] = "2026-08-18T10:00:00Z" });
        Assert.True(IsErr(fp));
        Assert.Contains("no footprint", Text(fp));
    }

    [Fact]
    public async Task Import_Reports_Errors_Or_Days_And_Ticks()
    {
        using var t = new TempData();
        var h = new DataVdrHost(t.Dir);
        var p = Proto(h, write: true);
        t.Write("in/bad.csv", "time,price\n2026-08-18 10:00:01,100\n2026-08-18 10:00:00,101\n");
        var bad = Json(await Tool(p, "vdr_data_import", new JsonObject { ["file"] = Path.Combine(t.Dir, "in", "bad.csv"), ["instrument"] = "OWN", ["point_value"] = 1 }));
        Assert.False(bad["ok"]!.GetValue<bool>());
        Assert.Contains("not sorted", bad["errors"]![0]!.GetValue<string>());
        Assert.Null(Instrument.Find("OWN"));

        t.Write("in/good.csv", "timestamp,price,size,side\n2026-08-18 13:30:00,100.25,2,B\n2026-08-18 13:30:01,100.5,1,S\n2026-08-19 13:30:00,101,1,B\n");
        var file = Path.Combine(t.Dir, "in", "good.csv");
        var chk = Json(await Tool(p, "vdr_data_import", new JsonObject { ["file"] = file, ["instrument"] = "OWN", ["check_only"] = true }));
        Assert.True(chk["ok"]!.GetValue<bool>());
        Assert.Equal(0, chk["written"]!.GetValue<int>());
        Assert.Null(Instrument.Find("OWN"));

        Assert.True(IsErr(await Tool(p, "vdr_data_import", new JsonObject { ["file"] = file, ["instrument"] = "OWN" })));   // nowy bez point_value
        var good = Json(await Tool(p, "vdr_data_import", new JsonObject { ["file"] = file, ["instrument"] = "OWN", ["point_value"] = 20, ["tick_size"] = 0.25 }));
        Assert.True(good["ok"]!.GetValue<bool>());
        Assert.Equal(3, good["ticks"]!.GetValue<long>());
        Assert.Equal(2, good["dayCount"]!.GetValue<int>());
        Assert.True(good["hasSide"]!.GetValue<bool>());
        Assert.Equal(TickDataKind.Trades, Instrument.Find("OWN")!.DataKind);
        Assert.Contains("added:OWN", h.Calls);
        Assert.True(File.Exists(file));
        Assert.True(IsErr(await Tool(p, "vdr_data_import", new JsonObject { ["file"] = "relative.csv", ["instrument"] = "OWN" })));
    }

    [Fact]
    public async Task Dukascopy_Fetch_Checks_Symbol_And_Range_And_Starts_In_Background()
    {
        using var t = new TempData();
        var h = new DataVdrHost(t.Dir);
        var p = Proto(h, write: true);
        var unknown = await Tool(p, "vdr_dukascopy_fetch", new JsonObject { ["symbol"] = "FOO", ["from"] = "2026-12-01" });
        Assert.True(IsErr(unknown));
        Assert.Contains("XAUUSD", Text(unknown));
        Assert.Contains("At most 31", Text(await Tool(p, "vdr_dukascopy_fetch", new JsonObject { ["symbol"] = "XAUUSD", ["from"] = "2026-01-01", ["to"] = "2026-03-01" })));
        Assert.Contains("Bad day", Text(await Tool(p, "vdr_dukascopy_fetch", new JsonObject { ["symbol"] = "XAUUSD", ["from"] = "01.12.2026" })));
        var ok = await Tool(p, "vdr_dukascopy_fetch", new JsonObject { ["symbol"] = "nas100", ["from"] = "2026-12-01", ["to"] = "2026-12-05" });
        Assert.False(IsErr(ok), Text(ok));
        Assert.Equal(["duka:USATECHIDXUSD:2026-12-01:2026-12-05"], h.Calls);
        Assert.True(Json(await Tool(p, "vdr_status"))["download"]!["running"]!.GetValue<bool>());
    }
}
