namespace VdReplay.Core.Custom;

/// <summary>Szablony nowego wskaźnika (edytor „New indicator”) i dokumentacja API (docs/INDICATOR-API.md wbudowany w Core — ten sam tekst w apce i w MCP).</summary>
public static class CustomTemplates
{
    public sealed record Template(string Id, string Title, string BaseName, string Code);

    public static IReadOnlyList<Template> All { get; } =
    [
        new("empty", "Empty", "My indicator", """
            // Custom indicator for VD Replay. API: "API help" in the editor (docs/INDICATOR-API.md).
            public class MyIndicator : Indicator
            {
                [InputParameter("Period", 0, 1, 999)]
                public int Period = 14;

                public MyIndicator()
                {
                    Name = "My indicator";
                    Description = "What it shows";
                    SeparateWindow = false;          // true = own pane under the chart
                    AddLineSeries("Value", Color.Blue, 1, LineStyle.Solid);
                }

                protected override void OnUpdate(UpdateArgs args)
                {
                    if (Count < Period) return;
                    SetValue(Sma(Period));           // offset 0 = this candle
                }
            }
            """),
        new("macross", "MA cross", "MA cross", """
            // Two moving averages on the price chart; a dot line marks where the fast one crosses the slow one.
            public class MaCross : Indicator
            {
                [InputParameter("Fast period", 0, 1, 500)]
                public int Fast = 9;

                [InputParameter("Slow period", 1, 2, 999)]
                public int Slow = 21;

                [InputParameter("Average", 2, variants: new object[] { "EMA", MaMode.EMA, "SMA", MaMode.SMA })]
                public MaMode Mode = MaMode.EMA;

                public MaCross()
                {
                    Name = "MA cross";
                    Description = "Fast and slow moving average, crosses marked";
                    SeparateWindow = false;
                    AddLineSeries("Fast", Color.Orange, 1, LineStyle.Solid);
                    AddLineSeries("Slow", Color.Blue, 2, LineStyle.Solid);
                    AddLineSeries("Cross", Color.White, 4, LineStyle.Points);
                }

                double Ma(int period, int offset) => Mode == MaMode.EMA ? Ema(period, PriceType.Close, offset) : Sma(period, PriceType.Close, offset);

                protected override void OnUpdate(UpdateArgs args)
                {
                    double fast = Ma(Fast, 0), slow = Ma(Slow, 0);
                    SetValue(fast, 0);
                    SetValue(slow, 1);
                    double pf = Ma(Fast, 1), ps = Ma(Slow, 1);
                    bool crossed = !double.IsNaN(pf) && !double.IsNaN(ps) && Math.Sign(fast - slow) != Math.Sign(pf - ps);
                    SetValue(crossed ? slow : double.NaN, 2);
                }
            }
            """),
        new("delta", "Delta (pane)", "Delta oscillator", """
            // Delta of each candle (aggressive buy − sell volume, from ticks) as columns in its own pane, with its average.
            public class DeltaOscillator : Indicator
            {
                [InputParameter("Average period", 0, 1, 200)]
                public int Period = 10;

                public DeltaOscillator()
                {
                    Name = "Delta oscillator";
                    Description = "Candle delta (columns) and its moving average";
                    SeparateWindow = true;
                    AddLineSeries("Delta", Color.Green, 1, LineStyle.Columns);
                    AddLineSeries("Average", Color.Orange, 2, LineStyle.Solid);
                    AddLineLevel(0, "Zero", Color.Gray, 1, LineStyle.Dot);
                }

                protected override void OnUpdate(UpdateArgs args)
                {
                    double d = Delta();                 // NaN when this candle has no tick data
                    SetValue(d, 0);
                    SetValue(Sma(Period, PriceType.Delta), 1);
                }
            }
            """),
    ];

    /// <summary>Tekst docs/INDICATOR-API.md (zasób wbudowany w VdReplay.Core).</summary>
    public static string ApiDoc
    {
        get
        {
            using var s = typeof(CustomTemplates).Assembly.GetManifestResourceStream("INDICATOR-API.md");
            if (s is null) return "API documentation is missing from this build.";
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
    }
}
