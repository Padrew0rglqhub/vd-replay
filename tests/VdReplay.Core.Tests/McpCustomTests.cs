using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using VdReplay.Core.Custom;
using VdReplay.Core.Mcp;

namespace VdReplay.Core.Tests;

/// <summary>e6h część C: narzędzia MCP własnych wskaźników — przełącznik, create → błąd → update → add_to_chart → values (prawdziwy klient HTTP), bez przecieku przyszłości.</summary>
public class McpCustomTests
{
    private const string Good = """
        public class AiSma : Indicator
        {
            [InputParameter("Period", 0, 1, 500)]
            public int Period = 3;
            public AiSma() { Name = "AI SMA"; SeparateWindow = false; AddLineSeries("sma", Color.Orange); AddLineSeries("delta"); }
            protected override void OnUpdate(UpdateArgs args)
            {
                SetValue(Sma(Period), 0);
                SetValue(Delta(), 1);
            }
        }
        """;

    private sealed class Rig : IDisposable
    {
        public readonly FakeVdrHost H = new() { OpenId = "open", NowUs = (FakeVdrHost.Day0 + 14 * 3600 + 125) * 1_000_000L };   // 14:02:05 UTC
        public readonly McpSettings S = new();
        public readonly McpServer Server;
        public readonly HttpClient Http = new();
        private int _id;

        public Rig()
        {
            H.Cat = new CustomCatalog(Path.Combine(H.DataDir, "indicators"), watch: false);
            Server = new McpServer(new McpProtocol(VdrTools.All(H), S.Allows, VdrTools.Instructions), 0, S.EnsureToken());
            Server.Start();
            Http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            Http.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        }

        public JsonObject Call(string tool, JsonObject? args = null)
        {
            var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args ?? [] } };
            var resp = Http.PostAsync(Server.Url(), new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            return (JsonObject)JsonNode.Parse(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult())!["result"]!;
        }

        public static bool Err(JsonObject r) => r["isError"]!.GetValue<bool>();
        public static string Text(JsonObject r) => r["content"]![0]!["text"]!.GetValue<string>();
        public JsonNode Data(string tool, JsonObject? args = null) { var r = Call(tool, args); Assert.False(Err(r), tool + ": " + Text(r)); return JsonNode.Parse(Text(r))!; }

        public void Dispose() { Server.Dispose(); Http.Dispose(); H.Cat?.Dispose(); }
    }

    [Fact]
    public void Switch_off_by_default_blocks_every_indicator_tool()
    {
        using var r = new Rig();
        Assert.False(r.S.AllowIndicators);
        foreach (var t in new[] { "vdr_indicator_api", "vdr_indicator_list_custom", "vdr_indicator_create" })
        {
            var res = r.Call(t, new JsonObject { ["name"] = "X", ["code"] = Good });
            Assert.True(Rig.Err(res));
            Assert.Contains("Allow AI to create indicators", Rig.Text(res));
        }
        Assert.Empty(r.H.Cat!.Entries);
    }

    [Fact]
    public void Create_error_update_add_values_over_http()
    {
        using var r = new Rig();
        r.S.AllowIndicators = true;
        Assert.StartsWith("# VD Replay", Rig.Text(r.Call("vdr_indicator_api")));

        // 1. kod z błędem (linia 8 kodu AI — znacznik AI dopisany na górze pliku nie przesuwa numeracji)
        var bad = Good.Replace("SetValue(Sma(Period), 0);", "SetValue(Sma(Period), 0)");
        var c1 = r.Data("vdr_indicator_create", new JsonObject { ["name"] = "AI SMA", ["code"] = bad });
        Assert.False(c1["ok"]!.GetValue<bool>());
        Assert.Equal(8, c1["errors"]![0]!["line"]!.GetValue<int>());
        Assert.True(r.H.Cat!.Find("AI SMA")!.Ai);
        Assert.True(Rig.Err(r.Call("vdr_indicator_create", new JsonObject { ["name"] = "AI SMA", ["code"] = Good })));   // już jest
        Assert.True(Rig.Err(r.Call("vdr_indicator_add_to_chart", new JsonObject { ["name"] = "AI SMA" })));            // nie kompiluje się

        // 2. zakazane API — ta sama kontrola co przy imporcie
        var evil = r.Data("vdr_indicator_update", new JsonObject { ["name"] = "AI SMA", ["code"] = Good.Replace("SetValue(Delta(), 1);", "SetValue(Delta(), 1); System.IO.File.Delete(\"x\");") });
        Assert.False(evil["ok"]!.GetValue<bool>());
        Assert.Contains(evil["errors"]!.AsArray(), e => e!["blocked"]?.GetValue<bool>() == true);

        // 3. poprawka
        var c2 = r.Data("vdr_indicator_update", new JsonObject { ["name"] = "AI SMA", ["code"] = Good });
        Assert.True(c2["ok"]!.GetValue<bool>(), c2.ToJsonString());
        Assert.Equal("main", c2["info"]!["placement"]!.GetValue<string>());
        var list = r.Data("vdr_indicator_list_custom")["indicators"]!.AsArray();
        Assert.Equal("AI SMA", Assert.Single(list)!["name"]!.GetValue<string>());
        Assert.StartsWith(CustomCatalog.AiMarker, r.Data("vdr_indicator_get_code", new JsonObject { ["name"] = "AI SMA" })["code"]!.GetValue<string>());

        // 4. na wykres z parametrem (nieznany parametr = błąd)
        Assert.True(Rig.Err(r.Call("vdr_indicator_add_to_chart", new JsonObject { ["name"] = "AI SMA", ["inputs"] = new JsonObject { ["Nope"] = 1 } })));
        var add = r.Data("vdr_indicator_add_to_chart", new JsonObject { ["name"] = "AI SMA", ["inputs"] = new JsonObject { ["Period"] = 2 } });
        Assert.Equal("custom:AI SMA", add["indicator_id"]!.GetValue<string>());
        Assert.Equal("2", r.H.Ind.CustomState("custom:AI SMA")!.Inputs["Period"]);
        var inds = r.Data("vdr_indicators", new JsonObject { ["chart"] = 1 })["charts"]![0]!["indicators"]!.AsArray();
        var item = inds.Single(i => i!["id"]!.GetValue<string>() == "custom:AI SMA")!;
        Assert.Equal(["sma", "delta"], item["series"]!.AsArray().Select(s => s!.GetValue<string>()));

        // 5. wartości: świeca 5m 14:00 w budowie (minuty 14:00 i 14:01 zamknięte przed 14:02:05), close = 20000 + minuta + 0.5
        var v = r.Data("vdr_indicator_values", new JsonObject { ["indicator_id"] = "custom:AI SMA", ["count"] = 3 });
        var rows = v["rows"]!.AsArray();
        Assert.Equal(3, rows.Count);
        Assert.Equal("2026-08-20T14:00:00Z", rows[^1]!["t"]!.GetValue<string>());
        Assert.True(rows[^1]!["forming"]!.GetValue<bool>());
        double Close(int minuteOfDay) => 20000 + minuteOfDay + 0.5;
        Assert.Equal((Close(14 * 60 + 1) + Close(13 * 60 + 59)) / 2, rows[^1]!["values"]!["sma"]!.GetValue<double>(), 6);
        Assert.Equal(4, rows[^1]!["values"]!["delta"]!.GetValue<double>());    // 2 minuty × (3 − 1)
        Assert.Equal(10, rows[^2]!["values"]!["delta"]!.GetValue<double>());   // pełna świeca 13:55: 5 × (3 − 1)

        // 6. przyszłość zatruta (minuty po czasie replaya) — wynik bez zmian
        var cut = FakeVdrHost.Day0 + 14 * 3600 + 120;
        for (var i = 0; i < r.H.Minutes.Length; i++)
            if (r.H.Minutes[i].Time >= cut) r.H.Minutes[i] = r.H.Minutes[i] with { Open = 1e7, High = 1e7, Low = 1, Close = 1e7, Buy = 100000, Sell = 0 };
        var v2 = r.Data("vdr_indicator_values", new JsonObject { ["indicator_id"] = "custom:AI SMA", ["count"] = 3 });
        Assert.Equal(rows.ToJsonString(), v2["rows"]!.AsArray().ToJsonString());

        // 7. usunięcie z wykresu i pliku (tylko wskaźnik od AI)
        Assert.Contains("File deleted", Rig.Text(r.Call("vdr_indicator_remove", new JsonObject { ["name"] = "AI SMA", ["delete_file"] = true })));
        Assert.False(r.H.Ind.IsAdded("custom:AI SMA"));
        Assert.Null(r.H.Cat.Find("AI SMA"));
    }

    [Fact]
    public void Remove_does_not_delete_users_file()
    {
        using var r = new Rig();
        r.S.AllowIndicators = true;
        r.H.Cat!.Save("Mine", Good);
        var res = r.Call("vdr_indicator_remove", new JsonObject { ["name"] = "Mine", ["delete_file"] = true });
        Assert.True(Rig.Err(res));
        Assert.NotNull(r.H.Cat.Find("Mine"));
    }

    [Fact]
    public void Runtime_error_is_reported_by_values()
    {
        using var r = new Rig();
        r.S.AllowIndicators = true;
        var code = "public class Boom : Indicator { public Boom() { AddLineSeries(\"x\"); } protected override void OnUpdate(UpdateArgs a) { if (Count > 5) throw new InvalidOperationException(\"bad data\"); SetValue(1); } }";
        Assert.True(r.Data("vdr_indicator_create", new JsonObject { ["name"] = "Boom", ["code"] = code })["ok"]!.GetValue<bool>());
        r.Data("vdr_indicator_add_to_chart", new JsonObject { ["name"] = "Boom" });
        var res = r.Call("vdr_indicator_values", new JsonObject { ["indicator_id"] = "custom:Boom" });
        Assert.True(Rig.Err(res));
        Assert.Contains("bad data", Rig.Text(res));
    }
}
