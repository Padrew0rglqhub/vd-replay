using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Mcp;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6g (serwer MCP): zębatka AI z sekcją MCP (wył./wł.), status na listwie, prawdziwy klient HTTP → serwer apki
/// (initialize, tools/list, odczyt sesji/trade'ów/zrzutu/rynku/wskaźników z obcięciem do czasu replaya, przełączniki zapisu i sterowania, rysunek AI).
/// Bez zmian w konfiguracji AI komputera (schowek podmieniony). <c>--snapshots &lt;katalog&gt; --set e6g</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6g(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6g: " + what); }

    private static void E6gSnapshots(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        McpService? mcp = null;
        try { E6gBody(svc, maxDays, Do, m => mcp = m); }
        catch (Exception ex) { CrashLog.Write("e6g checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { mcp?.Dispose(); AiSettingsView.Clipboard = t => { try { Clipboard.SetText(t); } catch (System.Runtime.InteropServices.ExternalException) { } }; }
    }

    /// <summary>Czeka na zadanie, pompując kolejkę UI (host MCP przechodzi na wątek UI przez Dispatcher).</summary>
    private static T Pump<T>(Task<T> t)
    {
        var f = new DispatcherFrame();
        t.ContinueWith(_ => f.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(f);
        return t.GetAwaiter().GetResult();
    }

    private static void E6gBody(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do, Action<McpService> keep)
    {
        var root = Path.Combine(Path.GetTempPath(), "vdr-snap-e6g-" + Guid.NewGuid().ToString("N")[..8]);
        var settings = new AppSettings();
        var ai = AiService.Init(settings.Ai, root);
        var m = settings.Ai.Mcp;
        Need6g(!m.On && !m.AllowWrite && !m.AllowControl, "MCP domyślnie wyłączony, zapis i sterowanie wył.");
        string? copied = null;
        AiSettingsView.Clipboard = t => copied = t;

        ChartCardView.NoPopups = true;
        var store = new SessionStore(Path.Combine(root, "data"));
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);
        const long M = 60_000_000L;
        var us0 = t0 * 1_000_000L;
        var vm = E6Session(svc, store, TradingLayout(dom: false), maxDays, t0, "NQ 20.08 MCP", settings);
        var hub = vm.Charts.Trading; var rv = vm.Replay; var chart = vm.Charts.Active;
        chart.AddIndicator("delta");
        var shell = E6Shell(vm);
        hub.Shots.Targets = () => { for (var i = 0; i < 2; i++) { shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout(); } return [shell]; };
        rv.MoveForSnapshot(us0 + 1 * M);
        Need6g(hub.Run(d => d.QuickEntry("MNQ", 1, QuickPrice.Market, 1)).Ok, "wejście MNQ");
        hub.Shots.FlushNow();
        var tid = hub.Broker!.Trades.Single().Id;
        rv.MoveForSnapshot(us0 + 6 * M); hub.Run(d => d.Flatten("MNQ")); hub.Shots.FlushNow();
        hub.SetNote(tid, "Long from the PDL retest.");
        hub.Save(force: true);
        rv.MoveForSnapshot(us0 + 9 * M + 25_000_000L);
        var now = rv.TimeUs;

        // ── wyłączony: zębatka AI i serwis bez nasłuchu ──
        var mcp = new McpService(ai, vm.Charts, rv, svc, Path.Combine(root, "data"));
        keep(mcp);
        vm.Mcp = mcp;
        Need6g(!mcp.Running && mcp.StatusText == "MCP: off", "wyłączony = brak nasłuchu: " + mcp.StatusText);
        Do("AI-settings-mcp-off.png", 720, 1040, () => AiSettingsWindow.Frame(new AiSettingsView(ai), "AI settings", () => { }));

        // ── włączony: port spoza domyślnego (prawdziwa apka może nasłuchiwać na swoim) ──
        m.Port = 47700 + Random.Shared.Next(800);
        m.On = true; ai.Touch();
        Need6g(mcp.Running && mcp.StatusText.StartsWith("MCP: listening :" + m.Port, StringComparison.Ordinal), "nasłuch: " + mcp.StatusText);
        var url = McpServer.Url(m.Port, m.Token);
        Need6g(m.Token.Length == 32, "token 32 znaki");

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        var id = 0;
        JsonNode Rpc(string method, JsonObject? prms = null)
        {
            var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method };
            if (prms is not null) o["params"] = prms;
            var resp = Pump(http.PostAsync(url, new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json")));
            Need6g(resp.IsSuccessStatusCode, method + " → HTTP " + (int)resp.StatusCode);
            return JsonNode.Parse(Pump(resp.Content.ReadAsStringAsync()))!;
        }
        JsonObject Call(string tool, JsonObject? args = null) => (JsonObject)Rpc("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args ?? [] })["result"]!;
        bool Err(JsonObject r) => r["isError"]!.GetValue<bool>();
        string Txt(JsonObject r) => r["content"]![0]!["text"]!.GetValue<string>();
        JsonNode Data(string tool, JsonObject? args = null) { var r = Call(tool, args); Need6g(!Err(r), tool + ": " + Txt(r)); return JsonNode.Parse(Txt(r))!; }

        var init = Rpc("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "snapshot-client", ["version"] = "1" } });
        Need6g(init["result"]!["serverInfo"]!["name"]!.GetValue<string>() == "vd-replay", "initialize");
        Need6g(Rpc("tools/list")["result"]!["tools"]!.AsArray().Count == 25, "25 narzędzi (17 z e6g + 7 wskaźników e6h + vdr_depth e7d)");
        Pump(Task.Delay(50).ContinueWith(_ => true));
        Need6g(mcp.StatusText.StartsWith("MCP: client connected", StringComparison.Ordinal), "status po połączeniu: " + mcp.StatusText);

        var st = Data("vdr_status");
        Need6g(st["session"]!["name"]!.GetValue<string>() == "NQ 20.08 MCP" && st["replayTimeUtc"]!.GetValue<string>() == McpMarket.Utc(now / 1_000_000L), "vdr_status: " + st.ToJsonString());
        var bars = Data("vdr_bars", new JsonObject { ["interval"] = "1m", ["count"] = 30 })["bars"]!.AsArray();
        var nowSec = now / 1_000_000L;
        Need6g(bars.Count == 30 && bars.All(b => McpMarket.ParseTime(b!["t"]!.GetValue<string>(), "t") < nowSec - nowSec % 60), "vdr_bars: tylko zamknięte minuty przed czasem replaya");
        var trades = Data("vdr_trades")["trades"]!.AsArray();
        Need6g(trades.Count == 1 && trades[0]!["note"]!.GetValue<string>() == "Long from the PDL retest.", "vdr_trades");
        var shot = trades[0]!["shots"]![0]!["file"]!.GetValue<string>();
        var img = Call("vdr_screenshot", new JsonObject { ["file"] = shot });
        Need6g(!Err(img) && img["content"]!.AsArray().Any(c => c!["type"]!.GetValue<string>() == "image"), "vdr_screenshot: obraz");
        Need6g(Err(Call("vdr_screenshot", new JsonObject { ["file"] = "../session.json" })), "vdr_screenshot poza shots/ odrzucony");
        var ticks = Data("vdr_ticks", new JsonObject { ["from"] = McpMarket.Utc(nowSec - 120), ["limit"] = 5000 });
        Need6g(ticks["ticks"]!.AsArray().All(t => string.CompareOrdinal(t!["t"]!.GetValue<string>(), McpMarket.Utc(nowSec)[..19]) <= 0), "vdr_ticks ≤ teraz");
        var inds = Data("vdr_indicators")["charts"]![0]!["indicators"]!.AsArray();
        Need6g(inds.Any(i => i!["id"]!.GetValue<string>() == "delta"), "vdr_indicators: delta na wykresie");
        var dv = Data("vdr_indicator_values", new JsonObject { ["indicator_id"] = "delta", ["count"] = 5 })["rows"]!.AsArray();
        Need6g(dv.Count == 5 && dv[^1]!["t"]!.GetValue<string>() == McpMarket.Utc(nowSec - nowSec % 60 - 60), "vdr_indicator_values 1m: ostatnia = ostatnia zamknięta minuta: " + dv[^1]!.ToJsonString());
        _ = Data("vdr_levels");
        _ = Data("vdr_profile", new JsonObject { ["from"] = McpMarket.Utc(nowSec - 3600) });

        // ── zapis i sterowanie: wył. → błąd, wł. → działa ──
        Need6g(Err(Call("vdr_set_note", new JsonObject { ["trade_id"] = tid, ["text"] = "AI: clean retest." })), "zapis zablokowany");
        Need6g(Err(Call("vdr_replay", new JsonObject { ["action"] = "pause" })), "sterowanie zablokowane");
        m.AllowWrite = true; m.AllowControl = true; ai.Touch();
        Need6g(!Err(Call("vdr_set_note", new JsonObject { ["trade_id"] = tid, ["text"] = "AI: clean retest of the PDL." })), "notatka AI");
        Need6g(hub.Notebook.NoteOf(tid).StartsWith("Long from the PDL retest.", StringComparison.Ordinal) && hub.Notebook.NoteOf(tid).EndsWith("AI: clean retest of the PDL.", StringComparison.Ordinal), "append pod notatką usera");
        var price = bars[^1]!["l"]!.GetValue<double>();
        Need6g(!Err(Call("vdr_draw", new JsonObject { ["type"] = "hline", ["price"] = price, ["text"] = "retest low" })), "rysunek AI");
        Need6g(vm.Charts.Drawings.For("NQ").Count(d => d.By == "ai") == 1, "rysunek oznaczony AI");
        Need6g(Err(Call("vdr_replay", new JsonObject { ["action"] = "jump", ["time"] = McpMarket.Utc(nowSec - 600) })), "skok wstecz odrzucony");
        Need6g(!Err(Call("vdr_replay", new JsonObject { ["action"] = "pause" })), "pauza");

        AiSettingsView.Clipboard(McpConfigs.All(url).First(c => c.Id == "claude").Snippet);
        Need6g(copied == $"claude mcp add --transport http --scope user vd-replay {url}", "kopiowanie konfiguracji Claude Code");

        Do("AI-settings-mcp-on.png", 720, 1660, () => AiSettingsWindow.Frame(new AiSettingsView(ai), "AI settings", () => { }));
        Do("Topbar-mcp-status.png", 1600, 900, () => E6Shell(vm));
        Need6g(Pump(mcp.ClearAiDrawings(null)) == 1 && vm.Charts.Drawings.For("NQ").Count(d => d.By == "ai") == 0, "Clear AI drawings");
        m.On = false; ai.Touch();
        Need6g(!mcp.Running, "wyłączenie zatrzymuje serwer");
        hub.Close();
    }
}
