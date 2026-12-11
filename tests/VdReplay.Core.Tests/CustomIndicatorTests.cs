using VdReplay.Core.Charting;
using VdReplay.Core.Custom;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

/// <summary>e6h część A: kompilacja wskaźników użytkownika (Roslyn), błędy z liniami, kontrola bezpieczeństwa, przeciek przyszłości, wyjątek, limit czasu, [InputParameter], port.</summary>
public class CustomIndicatorTests
{
    private static Candle[] Bars(int n, double start = 100)
    {
        var c = new Candle[n];
        for (var i = 0; i < n; i++)
        {
            var p = start + Math.Sin(i / 3.0) * 5 + i * 0.1;
            c[i] = new Candle { Time = 1_700_000_000 + i * 60L, Open = p - 0.5, High = p + 1, Low = p - 1, Close = p, Volume = 100 + i };
        }
        return c;
    }

    private const string Sma = """
        public class MySma : Indicator
        {
            [InputParameter("Period", 0, 1, 999)]
            public int Period = 5;

            public MySma()
            {
                Name = "My SMA";
                SeparateWindow = false;
                AddLineSeries("SMA", Color.Orange, 2, LineStyle.Solid);
            }

            protected override void OnUpdate(UpdateArgs args)
            {
                if (Count < Period) return;
                double s = 0;
                for (int i = 0; i < Period; i++) s += Close(i);
                SetValue(s / Period);
            }
        }
        """;

    private static CompileResult C(string code) { var r = IndicatorCompiler.Compile(code); return r; }

    private static CustomOutput Run(CompileResult r, Candle[] c, int count, Dictionary<string, string>? inputs = null, string key = "k")
    {
        var run = new CustomRun(r, inputs);
        return run.Update(c, count, key, "NQ", 0.25, null) ?? throw new Exception(run.Error);
    }

    [Fact]
    public void Compiles_and_reads_info()
    {
        var r = C(Sma);
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Equal("My SMA", r.Info!.Name);
        Assert.False(r.Info.SeparateWindow);
        Assert.Equal("SMA", Assert.Single(r.Info.Lines).Name);
        var inp = Assert.Single(r.Info.Inputs);
        Assert.Equal(("Period", "Period", "int", 1.0, 999.0, "5"), (inp.Member, inp.Label, inp.Type, inp.Min, inp.Max, inp.Default));
        Assert.Same(r, IndicatorCompiler.Compile(Sma));   // ten sam kod = z cache
    }

    [Fact]
    public void Sma_values_match_manual()
    {
        var c = Bars(50);
        var o = Run(C(Sma), c, 50);
        Assert.True(double.IsNaN(o.Lines[0][3]));
        Assert.Equal((c[45].Close + c[46].Close + c[47].Close + c[48].Close + c[49].Close) / 5, o.Lines[0][49], 9);
    }

    [Fact]
    public void Compile_errors_have_line_numbers()
    {
        var r = C("public class Bad : Indicator\n{\n    protected override void OnUpdate(UpdateArgs args)\n    {\n        SetValue(Clse());\n    }\n}\n");
        Assert.False(r.Ok);
        var e = Assert.Single(r.Errors);
        Assert.Equal(5, e.Line);
        Assert.Contains("Clse", e.Message);
    }

    [Fact]
    public void No_indicator_class_is_an_error()
    {
        var r = C("public class Foo { }");
        Assert.Contains("No indicator found", Assert.Single(r.Errors).Message);
    }

    [Theory]
    [InlineData("using System.IO;", "File.ReadAllText(\"x\");")]
    [InlineData("", "System.IO.File.WriteAllText(\"x\", \"y\");")]
    [InlineData("", "var c = new System.Net.Http.HttpClient();")]
    [InlineData("", "System.Diagnostics.Process.Start(\"cmd\");")]
    [InlineData("", "var t = GetType().GetMethods();")]
    [InlineData("", "var a = typeof(string).Assembly;")]
    [InlineData("", "System.Environment.Exit(1);")]
    [InlineData("", "System.Threading.Thread.Sleep(1);")]
    [InlineData("", "var s = new VdReplay.Core.Settings.SettingsStore(\"x\");")]
    public void Security_check_rejects_dangerous_apis(string usings, string stmt)
    {
        var r = C(usings + "\npublic class Evil : Indicator\n{\n    protected override void OnUpdate(UpdateArgs args)\n    {\n        " + stmt + "\n    }\n}\n");
        Assert.False(r.Ok);
        Assert.True(r.Errors.Any(e => e.Message.StartsWith("Not allowed", StringComparison.Ordinal) || e.Message.Contains("CS0234") || e.Message.Contains("CS0246")), string.Join(" | ", r.Errors));
        Assert.Null(r.Type);
    }

    [Fact]
    public void Security_check_rejects_unsafe_and_dllimport()
    {
        var a = C("public class U : Indicator { protected override void OnUpdate(UpdateArgs args) { unsafe { int x = 1; int* p = &x; } } }");
        Assert.Contains(a.Errors, e => e.Message.Contains("unsafe") || e.Message.Contains("CS0227"));
        var b = C("public class D : Indicator { [System.Runtime.InteropServices.DllImport(\"user32.dll\")] static extern int MessageBeep(uint t); }");
        Assert.False(b.Ok);
        Assert.Contains(b.Errors, e => e.Security);
    }

    [Fact]
    public void No_future_leak()
    {
        const string peek = """
            public class Peek : Indicator
            {
                public Peek() { AddLineSeries("next"); AddLineSeries("count"); }
                protected override void OnUpdate(UpdateArgs args)
                {
                    SetValue(Close(-1), 0);          // świeca „następna” — ma być NaN
                    SetValue(Count, 1);
                    SetValue(999, 0, -1);            // zapis w przyszłość — pominięty
                }
            }
            """;
        var c = Bars(40);
        var o = Run(C(peek), c, 30);
        for (var i = 0; i < 30; i++) Assert.True(double.IsNaN(o.Lines[0][i]));
        Assert.Equal(30, o.Lines[1][29]);
        // świece po czasie replaya zatrute — wynik SMA bez zmian
        var p = (Candle[])c.Clone();
        for (var i = 30; i < 40; i++) p[i] = new Candle { Time = p[i].Time, Open = 1e9, High = 1e9, Low = -1e9, Close = 1e9, Volume = 1 };
        var a = Run(C(Sma), c, 30); var b = Run(C(Sma), p, 30);
        Assert.Equal(a.Lines[0].Take(30), b.Lines[0].Take(30));
    }

    [Fact]
    public void Exception_disables_with_message_and_line()
    {
        var r = C("public class Boom : Indicator\n{\n    public Boom() { AddLineSeries(\"x\"); }\n    protected override void OnUpdate(UpdateArgs args)\n    {\n        if (Count == 10) throw new InvalidOperationException(\"kaboom\");\n        SetValue(Close());\n    }\n}\n");
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        var run = new CustomRun(r, null);
        Assert.Null(run.Update(Bars(20), 20, "k", "NQ", 0.25, null));
        Assert.Contains("kaboom", run.Error);
        Assert.Contains("line 6", run.Error);
        Assert.Null(run.Update(Bars(20), 20, "k", "NQ", 0.25, null));   // zostaje wyłączony
    }

    [Fact]
    public void Endless_loop_is_stopped_by_time_limit()
    {
        var r = C("public class Hang : Indicator { protected override void OnUpdate(UpdateArgs args) { if (Count < 3) return; while (true) { try { var x = 1; } catch { } } } }");
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        var old = CustomRun.LimitMs;
        CustomRun.LimitMs = 100;
        try
        {
            var run = new CustomRun(r, null);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Null(run.Update(Bars(10), 10, "k", "NQ", 0.25, null));
            Assert.True(sw.ElapsedMilliseconds < 5000);
            Assert.Contains("took longer", run.Error);
        }
        finally { CustomRun.LimitMs = old; }
    }

    [Fact]
    public void Recursion_is_stopped()
    {
        var r = C("public class Rec : Indicator { int F(int n) => n <= 0 ? 0 : G(n); int G(int n) { return F(n + 1); } protected override void OnUpdate(UpdateArgs args) { G(1); } }");
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        var run = new CustomRun(r, null);
        Assert.Null(run.Update(Bars(5), 5, "k", "NQ", 0.25, null));
        Assert.NotNull(run.Error);
    }

    [Fact]
    public void Input_parameters_are_applied_and_clamped()
    {
        var c = Bars(50);
        var r = C(Sma);
        var a = Run(r, c, 50, new() { ["Period"] = "2" });
        Assert.Equal((c[48].Close + c[49].Close) / 2, a.Lines[0][49], 9);
        var b = Run(r, c, 50, new() { ["Period"] = "5000" });   // max 999 → wszystko NaN przy 50 świecach
        Assert.True(double.IsNaN(b.Lines[0][49]));
        var d = Run(r, c, 50, new() { ["Period"] = "abc" });    // zła wartość = domyślna 5
        Assert.Equal(Run(r, c, 50).Lines[0][49], d.Lines[0][49]);
    }

    [Fact]
    public void Incremental_update_runs_only_new_bars()
    {
        var c = Bars(100);
        var run = new CustomRun(C(Sma), null);
        run.Update(c, 90, "k", "NQ", 0.25, null);
        Assert.Equal(90, run.Updates);
        var o = run.Update(c, 92, "k", "NQ", 0.25, null)!;
        Assert.Equal(93, run.Updates);   // świeca 89 (NewTick) + 90, 91
        Assert.Equal(Run(C(Sma), c, 92).Lines[0][91], o.Lines[0][91]);
        run.Update(c, 92, "other", "NQ", 0.25, null);   // inna seria = od zera
        Assert.Equal(93 + 92, run.Updates);
    }

    [Fact]
    public void Helpers_and_nested_builtin()
    {
        const string code = """
            public class H : Indicator
            {
                Indicator ema;
                public H() { AddLineSeries("ema"); AddLineSeries("nested"); AddLineSeries("atr"); AddLineSeries("hh"); AddLineSeries("sma"); }
                protected override void OnInit() { ema = Core.Indicators.BuiltIn.EMA(10); AddIndicator(ema); }
                protected override void OnUpdate(UpdateArgs args)
                {
                    SetValue(Ema(10), 0); SetValue(ema.GetValue(), 1); SetValue(Atr(3), 2); SetValue(Highest(4), 3); SetValue(Sma(4), 4);
                }
            }
            """;
        var r = C(code);
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        var c = Bars(60);
        var o = Run(r, c, 60);
        double e = c[0].Close; var k = 2.0 / 11;
        for (var i = 1; i < 60; i++) e = k * c[i].Close + (1 - k) * e;
        Assert.Equal(e, o.Lines[0][59], 9);
        Assert.Equal(e, o.Lines[1][59], 9);
        Assert.True(double.IsNaN(o.Lines[0][8]));
        double tr(int i) => Math.Max(c[i].High, c[i - 1].Close) - Math.Min(c[i].Low, c[i - 1].Close);
        Assert.Equal((tr(59) + tr(58) + tr(57)) / 3, o.Lines[2][59], 9);
        Assert.Equal(new[] { c[56].High, c[57].High, c[58].High, c[59].High }.Max(), o.Lines[3][59], 9);
        Assert.Equal((c[56].Close + c[57].Close + c[58].Close + c[59].Close) / 4, o.Lines[4][59], 9);
    }

    [Fact]
    public void Delta_from_flow_and_nan_without_ticks()
    {
        const string code = "public class D : Indicator { public D() { AddLineSeries(\"d\"); } protected override void OnUpdate(UpdateArgs a) { SetValue(Delta()); } }";
        var r = C(code);
        var c = Bars(5);
        var run = new CustomRun(r, null);
        var o = run.Update(c, 5, "k", "NQ", 0.25, () => (new double[] { 1, 2, 3, 4, 5 }, new double[] { 0, 0, 1, 1, double.NaN }))!;
        Assert.Equal(new[] { 1.0, 2, 2, 3 }, o.Lines[0].Take(4));
        Assert.True(double.IsNaN(o.Lines[0][4]));
        var o2 = new CustomRun(r, null).Update(c, 5, "k", "NQ", 0.25, null)!;
        Assert.True(double.IsNaN(o2.Lines[0][0]));
    }

    /// <summary>Wskaźnik w stylu wzorzec (using TradingPlatform.BusinessLayer, System.Drawing, konstruktor z base(), GetPrice/PriceType, AddLineLevel) — bez zmian w kodzie.</summary>
    [Fact]
    public void Platform_style_indicator_ports()
    {
        const string qt = """
            using System;
            using System.Drawing;
            using TradingPlatform.BusinessLayer;

            namespace MyIndicators
            {
                public class IndicatorMomentumSma : Indicator
                {
                    [InputParameter("Period of momentum", 0, 1, 999, 1, 0)]
                    public int Period = 10;

                    [InputParameter("Sources prices", 1, variants: new object[] { "Close", PriceType.Close, "Open", PriceType.Open })]
                    public PriceType SourcePrice = PriceType.Close;

                    public IndicatorMomentumSma() : base()
                    {
                        Name = "Momentum";
                        Description = "Momentum = price - price N bars ago";
                        AddLineSeries("Momentum", Color.DodgerBlue, 1, LineStyle.Solid);
                        AddLineLevel(0, "Zero", Color.Gray, 1, LineStyle.Dash);
                        SeparateWindow = true;
                    }

                    protected override void OnInit() { }

                    protected override void OnUpdate(UpdateArgs args)
                    {
                        if (Count <= Period) return;
                        SetValue(GetPrice(SourcePrice) - GetPrice(SourcePrice, Period));
                    }
                }
            }
            """;
        var r = C(qt);
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.True(r.Info!.SeparateWindow);
        Assert.Single(r.Info.Levels);
        Assert.Equal(2, r.Info.Inputs.Count);
        Assert.Equal(["Close", "Open"], r.Info.Inputs[1].Variants.Select(v => v.Label));
        var c = Bars(30);
        var o = Run(r, c, 30, new() { ["Period"] = "3", ["SourcePrice"] = "Open" });
        Assert.Equal(c[29].Open - c[26].Open, o.Lines[0][29], 9);
    }

    [Fact]
    public void Catalog_save_load_hot_reload_and_registry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-cat-" + Guid.NewGuid().ToString("N")[..8]);
        using var cat = new CustomCatalog(dir);
        var prev = CustomCatalog.Current;
        CustomCatalog.Current = cat;
        try
        {
            var e = cat.Save("My SMA", Sma, ai: true);
            Assert.True(e.Ok, string.Join("\n", e.Result.Errors));
            Assert.True(e.Ai);
            Assert.True(File.Exists(Path.Combine(dir, "My SMA.cs")));
            var changed = new ManualResetEventSlim();
            cat.Changed += n => { if (n == "My SMA" && cat.Find(n) is { Ok: false }) changed.Set(); };
            File.WriteAllText(Path.Combine(dir, "My SMA.cs"), Sma.Replace("Close(i)", "Clse(i)"));   // edycja na dysku = hot reload
            Assert.True(changed.Wait(10000), "hot reload");
            Assert.False(cat.Find("My SMA")!.Ok);

            cat.Save("My SMA", Sma);
            var s = new IndicatorSettings();
            Assert.True(s.Add("custom:My SMA"));
            Assert.True(s.IsAdded("custom:My SMA"));
            var d = IndicatorRegistry.Find("custom:My SMA")!;
            Assert.Equal(IndicatorPlacement.Main, d.Placement);
            Assert.Equal("My SMA 5", IndicatorRegistry.Title(d, s));
            s.Custom[0].Inputs["Period"] = "9";
            Assert.Equal("My SMA 9", IndicatorRegistry.Title(d, s));
            Assert.Contains(IndicatorRegistry.Added(s), x => x.Id == "custom:My SMA");
            var cl = s.Clone(); cl.Custom[0].Inputs["Period"] = "1";
            Assert.Equal("9", s.Custom[0].Inputs["Period"]);
            Assert.True(s.HasState);
            s.Remove("custom:My SMA");
            Assert.Empty(s.Custom);
        }
        finally { CustomCatalog.Current = prev; }
    }

    [Fact]
    public void Settings_json_roundtrip_keeps_custom()
    {
        var s = new IndicatorSettings();
        s.Custom.Add(new CustomIndicatorState { Name = "A", Inputs = { ["Period"] = "7" }, Colors = { "#112233", null }, Height = 90 });
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var b = System.Text.Json.JsonSerializer.Deserialize<IndicatorSettings>(json)!;
        b.Normalize();
        Assert.Equal("7", b.Custom.Single().Inputs["Period"]);
        Assert.Equal(90, b.Custom[0].Height);
        Assert.Equal(2, b.Custom[0].Colors.Count);
    }
}
