using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Custom;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Mcp;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6h (własne wskaźniki w C#): menu Indicators → Custom, edytor z błędem kompilacji, własne wskaźniki na wykresie
/// (na cenie i w podoknie, znaczek AI, wiersz z błędem), zębatka własnego wskaźnika, ostrzeżenie przy imporcie, pomoc API.
/// Katalog wskaźników w katalogu tymczasowym (nic nie trafia do &lt;data&gt;/indicators użytkownika). <c>--snapshots &lt;katalog&gt; --set e6h</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6h(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6h: " + what); }

    private static void E6hSnapshots(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var prev = CustomCatalog.Current;
        try { E6hBody(svc, maxDays, dir, Do); }
        catch (Exception ex) { CrashLog.Write("e6h checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { CustomCatalog.Current?.Dispose(); CustomCatalog.Current = prev; }
    }

    private const string E6hBroken = """
        // RSI written in a hurry — does not compile yet
        public class QuickRsi : Indicator
        {
            [InputParameter("Period", 0, 2, 200)]
            public int Period = 14;

            public QuickRsi()
            {
                Name = "Quick RSI";
                AddLineSeries("RSI", Color.Violet, 1, LineStyle.Solid);
                AddLineLevel(70); AddLineLevel(30);
            }

            protected override void OnUpdate(UpdateArgs args)
            {
                double up = 0, down = 0;
                for (int i = 0; i < Period; i++)
                {
                    double ch = Close(i) - Close(i + 1)
                    if (ch > 0) up += ch; else down -= ch;
                }
                SetValue(100 - 100 / (1 + up / Math.Max(down, 1e-9)));
                System.IO.File.WriteAllText("rsi.txt", "x");
            }
        }
        """;

    private static void E6hBody(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var root = Path.Combine(Path.GetTempPath(), "vdr-snap-e6h-" + Guid.NewGuid().ToString("N")[..8]);
        var cat = CustomHub.Use(new CustomCatalog(Path.Combine(root, "indicators"), watch: false));
        var tpl = CustomTemplates.All.ToDictionary(t => t.Id);
        var ma = cat.Save("MA cross", tpl["macross"].Code);
        var dosc = cat.Save("Delta oscillator", tpl["delta"].Code, ai: true);
        var bad = cat.Save("Quick RSI", E6hBroken);
        Need6h(ma.Ok && dosc.Ok && dosc.Ai, "szablony się kompilują: " + string.Join(" | ", ma.Result.Errors.Concat(dosc.Result.Errors)));
        Need6h(!bad.Ok && bad.Result.Errors.Any(e => e.Line == 19), "błąd składni w linii 19: " + string.Join(" | ", bad.Result.Errors));
        Need6h(CustomTemplates.ApiDoc.StartsWith("# VD Replay", StringComparison.Ordinal), "dokumentacja API wbudowana");

        var st = new SessionStore(Path.Combine(root, "sessions"));
        MainShell Chart(string name, bool withBroken)
        {
            var ind = new IndicatorSettings { Volume = true };
            ind.Custom.Add(new CustomIndicatorState { Name = "MA cross" });
            ind.Custom.Add(new CustomIndicatorState { Name = "Delta oscillator", Height = 150 });
            if (withBroken) ind.Custom.Add(new CustomIndicatorState { Name = "Quick RSI" });
            return VaSession(svc, st, maxDays, "NQ", "5m", c => { c.VaToolbar = false; c.Indicators = ind; }, 110, 0, name);
        }
        void Prerender(FrameworkElement e) { var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }

        // ── własne wskaźniki na wykresie: MA cross na cenie, Delta oscillator (AI) w podoknie, Quick RSI z błędem w legendzie ──
        Do("Chart-custom-price-and-pane.png", 1600, 900, () =>
        {
            var shell = Chart("custom chart", true);
            Prerender(shell);
            var plot = shell.ChartCard.Plot;
            var (o1, e1) = plot.CustomResult("MA cross");
            Need6h(e1 is null && o1 is { } x1 && double.IsFinite(x1.Lines[0][x1.Count - 1]) && double.IsFinite(x1.Lines[1][x1.Count - 1]), "MA cross policzony: " + e1);
            var (o2, e2) = plot.CustomResult("Delta oscillator");
            Need6h(e2 is null && o2 is { } x2 && Enumerable.Range(Math.Max(0, x2.Count - 30), Math.Min(30, x2.Count)).Any(i => double.IsFinite(x2.Lines[0][i])), "delta z ticków w ostatnich świecach: " + e2);
            Need6h(plot.CustomResult("Quick RSI").Error?.StartsWith("Does not compile", StringComparison.Ordinal) == true, "błąd kompilacji w legendzie");
            // zapis w workspace/sesji: stan własnych wskaźników w specyfikacji wykresu
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
            Need6h(vm.ToSpec().Indicators?.Custom.Select(c => c.Name).SequenceEqual(["MA cross", "Delta oscillator", "Quick RSI"]) == true, "własne wskaźniki w zapisie sesji");
            shell.ChartCard.Plot.SimulateLegendHover("custom:Delta oscillator", -1);
            return shell;
        });

        // ── menu Indicators → Custom ──
        Do("Indicators-menu-custom.png", 1600, 900, () =>
        {
            var shell = Chart("custom menu", false);
            Prerender(shell);
            return PickerOver(shell, "");
        });

        // ── zębatka własnego wskaźnika: parametry z [InputParameter] i kolory linii ──
        Do("Custom-settings.png", 1600, 900, () =>
        {
            var shell = Chart("custom settings", false);
            Prerender(shell);
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
            vm.Indicators.CustomState("custom:MA cross")!.Inputs["Fast"] = "5";
            vm.IndicatorsChanged();
            Prerender(shell);
            Need6h(IndicatorRegistry.Title(IndicatorRegistry.Find("custom:MA cross")!, vm.Indicators) == "MA cross 5 21 EMA", "parametry w legendzie: " + IndicatorRegistry.Title(IndicatorRegistry.Find("custom:MA cross")!, vm.Indicators));
            var row = shell.ChartCard.Plot.LegendRowOf("custom:MA cross");
            var card = IndicatorViews.Settings(vm, "custom:MA cross");
            var at = shell.ChartCard.Plot.TranslatePoint(new Point(row.X, row.Bottom + 4), shell);
            var canvas = new System.Windows.Controls.Canvas { IsHitTestVisible = false, Width = 1600, Height = 900 };
            System.Windows.Controls.Canvas.SetLeft(card, at.X); System.Windows.Controls.Canvas.SetTop(card, at.Y);
            canvas.Children.Add(card);
            return new System.Windows.Controls.Grid { Children = { shell, canvas } };
        });

        // ── edytor z błędem kompilacji (klik w błąd = skok do linii) ──
        Do("Editor-compile-error.png", 980, 760, () =>
        {
            var view = new IndicatorEditorView("Quick RSI", null);
            var r = view.Compile();
            Need6h(!r.Ok && r.Errors[0].Line == 19, "Compile pokazuje błąd z linią");
            view.JumpTo(r.Errors[0]);
            Need6h(view.Editor.TextArea.Caret.Line == 19, "klik w błąd = kursor w linii 19");
            // ten sam plik po poprawce: kontrola bezpieczeństwa (File.WriteAllText) zgłasza zakaz
            view.Editor.Text = E6hBroken.Replace("Close(i + 1)\n", "Close(i + 1);\n");
            var r2 = view.Compile();
            Need6h(!r2.Ok && r2.Errors.Any(e => e.Security), "po poprawce składni: zakaz File: " + string.Join(" | ", r2.Errors));
            view.Editor.Text = E6hBroken;
            view.JumpTo(view.Compile().Errors[0]);
            return AiSettingsWindow.Frame(view, view.Title, () => { });
        });

        // ── nowy wskaźnik z szablonu: Save + Add to chart ──
        {
            var ws = new ChartWorkspace(svc, new VdReplay.Core.Settings.AppSettings());
            var view = new IndicatorEditorView(null, ws.Active, "delta");
            var saved = view.Save();
            Need6h(saved is { Ok: true, Name: "Delta oscillator 2" } && File.Exists(cat.PathOf("Delta oscillator 2")), "New → Save pod wolną nazwą: " + saved?.Name);
        }

        // ── import: ostrzeżenie, kopia pod wolną nazwą, znacznik AI zdjęty ──
        var ext = Path.Combine(root, "downloads");
        Directory.CreateDirectory(ext);
        var src = Path.Combine(ext, "MA cross.cs");
        File.WriteAllText(src, CustomCatalog.AiMarker + "\n" + tpl["macross"].Code);
        var imp = cat.Import(src);
        Need6h(imp is { Name: "MA cross 2", Ok: true, Ai: false }, "import pod wolną nazwą, bez znacznika AI: " + imp.Name);
        Do("Import-warning.png", 520, 330, () => AiSettingsWindow.Frame(CustomIndicatorUi.ImportWarning(src, () => { }, () => { }), "Import indicator", () => { }));
        Do("Api-help.png", 820, 1400, () => AiSettingsWindow.Frame(CustomIndicatorUi.ApiHelpView(), "Indicator API", () => { }));

        E6hMcp(svc, maxDays, root, Do);
    }

    /// <summary>Część C prawdziwym klientem HTTP do serwera apki: przełącznik wył. → odmowa; wł. → create z błędem → update → add_to_chart → values; wykres ze wskaźnikiem od AI.</summary>
    private static void E6hMcp(ChartDataService svc, int? maxDays, string root, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var settings = new VdReplay.Core.Settings.AppSettings();
        var ai = AiService.Init(settings.Ai, root);
        var m = settings.Ai.Mcp;
        Need6h(!m.AllowIndicators, "„Allow AI to create indicators” domyślnie wył.");
        ChartCardView.NoPopups = true;
        var store = new SessionStore(Path.Combine(root, "data"));
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);
        var vm = E6Session(svc, store, TradingLayout(dom: false), maxDays, t0, "NQ 20.08 indicators", settings);
        var rv = vm.Replay;
        rv.MoveForSnapshot(t0 * 1_000_000L + 9 * 60_000_000L + 25_000_000L);
        var mcp = new McpService(ai, vm.Charts, rv, svc, Path.Combine(root, "data"));
        try { E6hMcpCalls(vm, mcp, ai, m, Do); }
        finally { mcp.Dispose(); }
    }

    private static void E6hMcpCalls(ShellViewModel vm, McpService mcp, AiService ai, McpSettings m, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var rv = vm.Replay;
        vm.Mcp = mcp;
        m.Port = 47700 + Random.Shared.Next(800);
        m.On = true; ai.Touch();
        Need6h(mcp.Running, "serwer MCP: " + mcp.StatusText);
        var url = McpServer.Url(m.Port, m.Token);
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        var id = 0;
        JsonObject Call(string tool, JsonObject? args = null)
        {
            var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args ?? [] } };
            var resp = Pump(http.PostAsync(url, new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json")));
            return (JsonObject)JsonNode.Parse(Pump(resp.Content.ReadAsStringAsync()))!["result"]!;
        }
        bool Err(JsonObject r) => r["isError"]!.GetValue<bool>();
        string Txt(JsonObject r) => r["content"]![0]!["text"]!.GetValue<string>();
        JsonNode Data(string tool, JsonObject? args = null) { var r = Call(tool, args); Need6h(!Err(r), tool + ": " + Txt(r)); return JsonNode.Parse(Txt(r))!; }

        var code = CustomTemplates.All.First(t => t.Id == "delta").Code.Replace("Delta oscillator", "AI delta");
        Need6h(Err(Call("vdr_indicator_create", new JsonObject { ["name"] = "AI delta", ["code"] = code })), "przełącznik wył. = odmowa");
        m.AllowIndicators = true; ai.Touch();
        var c1 = Data("vdr_indicator_create", new JsonObject { ["name"] = "AI delta", ["code"] = code.Replace("SetValue(d, 0);", "SetValue(d, 0)") });
        Need6h(!c1["ok"]!.GetValue<bool>() && c1["errors"]![0]!["line"]!.GetValue<int>() > 0, "create z błędem → błędy z linią");
        var c2 = Data("vdr_indicator_update", new JsonObject { ["name"] = "AI delta", ["code"] = code });
        Need6h(c2["ok"]!.GetValue<bool>(), "update → kompiluje się: " + c2.ToJsonString());
        var add = Data("vdr_indicator_add_to_chart", new JsonObject { ["name"] = "AI delta", ["inputs"] = new JsonObject { ["Period"] = 5 } });
        var chart = vm.Charts.Active;
        Need6h(chart.Indicators.CustomState("custom:AI delta")?.Inputs.GetValueOrDefault("Period") == "5", "dodany na aktywny wykres z parametrem: " + add.ToJsonString());
        var rows = Data("vdr_indicator_values", new JsonObject { ["indicator_id"] = "custom:AI delta", ["count"] = 5 })["rows"]!.AsArray();
        var nowSec = rv.TimeUs / 1_000_000L;
        Need6h(rows.Count == 5 && rows.All(r => McpMarket.ParseTime(r!["t"]!.GetValue<string>(), "t") <= nowSec) && rows.Any(r => r!["values"]!["Delta"] is not null), "values do czasu replaya: " + rows.ToJsonString());
        Need6h(CustomHub.Catalog!.Find("AI delta")!.Ai, "znacznik AI");
        Do("Chart-ai-indicator-via-mcp.png", 1600, 900, () => E6Shell(vm));
        Need6h(Data("vdr_indicator_list_custom")["indicators"]!.AsArray().Any(i => i!["name"]!.GetValue<string>() == "AI delta" && i["charts"]!.AsArray().Count == 1), "lista: na jednym wykresie");
        Call("vdr_indicator_remove", new JsonObject { ["name"] = "AI delta", ["delete_file"] = true });
        Need6h(!chart.Indicators.IsAdded("custom:AI delta") && CustomHub.Catalog!.Find("AI delta") is null, "remove + delete_file");
        m.On = false; ai.Touch();
        vm.Charts.Trading.Close();
    }
}
