using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Core.Custom;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Mcp;

/// <summary>
/// Wskaźniki wykresów dla MCP (vdr_indicators / vdr_indicator_values). Serie liczone tym samym kodem co wykres (DeltaSeries, VaVwap),
/// ale ze świec zbudowanych wyłącznie z minut M1 zamkniętych przed czasem replaya — zero przecieku przyszłości.
/// Elementy czysto wizualne (profile VA, TPO, footprint, statystyki czasu, power trades) są na liście z adnotacją i wskazaniem narzędzia z danymi.
/// </summary>
public static class McpIndicators
{
    public const int MaxRows = 1000;

    public sealed record Item(string Id, string Name, string Placement, bool Hidden, object? Settings, string[] Series, string? Note);

    /// <summary>Wskaźniki i nakładki wykresu.</summary>
    public static List<Item> List(VdrChart c, CustomCatalog? catalog = null)
    {
        catalog ??= CustomCatalog.Current;
        var res = new List<Item>();
        if (c.Tpo) { res.Add(new("tpo", "TPO chart", "main", false, null, [], "Visual TPO chart — not a series. Use vdr_profile for volume at price.")); return res; }
        var ind = c.Indicators ?? new IndicatorSettings();
        foreach (var d in IndicatorRegistry.Added(ind))
        {
            if (!d.BuiltIn) { res.Add(CustomItem(d, ind, catalog)); continue; }
            if (d.Id == IndicatorRegistry.Heatmap)
            {
                var hm = ind.Heat;
                res.Add(new(d.Id, IndicatorRegistry.Title(d, ind), "main", ind.IsHidden(d.Id),
                    new { scale = hm.Scale == Depth.HeatScale.Auto ? $"auto {hm.Percentile}th percentile" : $"manual {hm.ManualMax} contracts", opacity = hm.Opacity, sides = hm.Sides == Depth.HeatSides.Separate ? "separate" : "combined", minSize = hm.MinSize },
                    [], "Visual order book heat map — use vdr_depth for the book at a time or a range summary."));
                continue;
            }
            if (d.Id == IndicatorRegistry.ProfileLevels)
            {
                var pl = ind.ProfileLevels;
                res.Add(new(d.Id, d.Name, "main", ind.IsHidden(d.Id), new { rowTicks = pl.RowTicks, valueAreaPct = pl.ValueAreaPct, compositeDays = pl.CompositeDays, nakedDays = pl.NakedDays }, [], "Visual — profile levels (POC, VAH/VAL, nodes, naked POCs); use vdr_profile for the numbers."));
                continue;
            }
            if (d.Id == IndicatorRegistry.FlowMap)
            {
                var fm = ind.FlowMap;
                res.Add(new(d.Id, d.Name, "main", ind.IsHidden(d.Id), new { session = fm.Show.ToString(), outlierMult = fm.OutlierMult, minDelta = fm.MinDelta, minStars = fm.MinStars }, [], "Visual — delta/volume profile strip, levels and star-scored zones; use vdr_profile / vdr_footprint for the numbers."));
                continue;
            }
            string[] series = d.Id switch
            {
                IndicatorRegistry.Volume => ["volume"],
                IndicatorRegistry.Delta => ["delta", "delta_high", "delta_low"],
                _ => ind.CvdMa ? ["cvd_open", "cvd_high", "cvd_low", "cvd_close", "cvd_ma"] : ["cvd_open", "cvd_high", "cvd_low", "cvd_close"],
            };
            object? set = d.Id == IndicatorRegistry.Cvd ? new { reset = ind.Reset switch { CvdReset.RthOpen => "RTH open", CvdReset.None => "none", _ => "trading day" }, ma = ind.CvdMa, maPeriod = ind.CvdMaPeriod } : null;
            res.Add(new(d.Id, IndicatorRegistry.Title(d, ind), d.Placement == IndicatorPlacement.Main ? "main" : "pane", ind.IsHidden(d.Id), set, series, null));
        }
        var va = c.Va;
        if (va is not null)
        {
            for (var i = 0; i < va.Vwaps.Length; i++)
                if (va.Vwaps[i].Enabled) res.Add(new($"vwap{i + 1}", $"VWAP #{i + 1}", "main", false, VwapInfo(va.Vwaps[i]), ["vwap", "std", .. BandNames(va.Vwaps[i])], null));
            foreach (var cv in va.CustomVwaps)
                res.Add(new($"cvwap{cv.Id}", $"Custom VWAP {cv.Id}", "main", false, new { anchorUtc = McpMarket.Utc(cv.LeftSec), vwap = VwapInfo(cv.Cfg) }, ["vwap", "std", .. BandNames(cv.Cfg)], null));
            const string prof = "Visual volume-profile overlay — not a series. Use vdr_profile (POC/VAH/VAL for any range) or vdr_levels.";
            if (va.Left.Enabled) res.Add(new("va_left", "Volume profile (left)", "main", false, null, [], prof));
            if (va.Right.Enabled) res.Add(new("va_right", "Volume profile (right)", "main", false, null, [], prof));
            for (var i = 0; i < va.Steps.Length; i++) if (va.Steps[i].Enabled) res.Add(new($"step{i + 1}", $"Session profiles #{i + 1}", "main", false, null, [], prof));
            foreach (var p in va.CustomProfiles)
                res.Add(new($"cprofile{p.Id}", $"Custom profile {p.Id}", "main", false, new { fromUtc = McpMarket.Utc(p.FromSec), toUtc = McpMarket.Utc(p.ToSec) }, [], prof + " Pass its from/to to vdr_profile."));
            if (va.Ts.Enabled) res.Add(new("ts", "Time & sales overlay", "main", false, null, [], "Visual — use vdr_ticks."));
            if (va.TimeStats.Enabled) res.Add(new("timestats", "Time statistics", "main", false, null, [], "Visual — not a series."));
            if (va.TimeHist.Enabled) res.Add(new("timehist", "Time histogram", "main", false, null, [], "Visual — not a series."));
            if (va.Bubbles.Enabled) res.Add(new("bubbles", "Order bubbles", "main", false, new { minSize = va.Bubbles.MinSize, aggregationMs = va.Bubbles.AggregationMs, detectAbsorption = va.Bubbles.DetectAbsorption, absorbTicks = va.Bubbles.AbsorbTicks, absorbSeconds = va.Bubbles.AbsorbSeconds }, [], "Visual markers of large single orders — use vdr_ticks."));
            for (var i = 0; i < va.Power.Length; i++) if (va.Power[i].Enabled || va.PowerRth?[i].Enabled == true) res.Add(new($"power{i + 1}", $"Power trades #{i + 1}", "main", false, null, [], "Visual markers of big trades — use vdr_ticks."));
        }
        if (c.Footprint) res.Add(new("footprint", "Footprint", "main", false, null, [], "Visual — use vdr_footprint."));
        return res;
    }

    /// <summary>Własny wskaźnik (e6h): serie = nazwy linii; ustawienia = wartości [InputParameter]; nie kompiluje się = bez serii, z notatką.</summary>
    private static Item CustomItem(IndicatorDef d, IndicatorSettings ind, CustomCatalog? catalog)
    {
        var name = CustomCatalog.NameOf(d.Id)!;
        var st = ind.CustomState(d.Id);
        var e = catalog?.Find(name);
        if (e is not { Ok: true })
            return new(d.Id, d.Name, "main", ind.IsHidden(d.Id), null, [], e is null ? "Custom indicator file is missing." : "Custom indicator does not compile: " + e.Result.Errors.FirstOrDefault());
        var info = e.Result.Info!;
        var set = info.Inputs.ToDictionary(i => i.Member, i => st is not null && st.Inputs.TryGetValue(i.Member, out var v) ? v : i.Default);
        return new(d.Id, IndicatorRegistry.Title(d, ind) + (e.Ai ? " (AI)" : ""), info.SeparateWindow ? "pane" : "main", ind.IsHidden(d.Id), set, SeriesNames(info), "Custom C# indicator.");
    }

    private static string[] SeriesNames(IndicatorInfo info)
    {
        var res = new List<string>();
        foreach (var l in info.Lines) { var n = l.Name; for (var k = 2; res.Contains(n); k++) n = l.Name + "_" + k; res.Add(n); }
        return [.. res];
    }

    private static object VwapInfo(VwapSettings s) => new
    {
        period = s.Rolling ? $"rolling {s.RollingPeriod} candles" : $"{s.Value} {s.Unit.ToString().ToLowerInvariant()}",
        price = s.Price.ToString(), stdType = s.StdType.ToString(),
        bands = VwapSettings.BandMultipliers.Where((_, i) => i < s.BandOn.Length && s.BandOn[i]).ToArray(),
    };

    private static IEnumerable<string> BandNames(VwapSettings s)
    {
        for (var i = 0; i < VwapSettings.BandMultipliers.Length; i++)
            if (i < s.BandOn.Length && s.BandOn[i])
            {
                var m = VwapSettings.BandMultipliers[i].ToString(CultureInfo.InvariantCulture);
                yield return "upper_" + m; yield return "lower_" + m;
            }
    }

    public sealed record Row(string T, string Local, bool? Forming, Dictionary<string, double?> Values);
    public sealed record Result(string Id, string Name, string Interval, List<Row> Rows);

    /// <summary>
    /// Wartości wskaźnika per świeca do czasu replaya: ostatnie <paramref name="count"/> świec albo od–do. Rozgrzewka 35 dni wstecz (okresy VWAP do miesiąca, reset CVD).
    /// </summary>
    public static Result Values(VdrChart chart, string id, M1Bar[] m1, long nowUs, long firstTickSec, int count, long? fromSec, long? toSec, CustomCatalog? catalog = null)
    {
        catalog ??= CustomCatalog.Current;
        var item = List(chart, catalog).FirstOrDefault(i => i.Id == id) ?? throw new McpToolException($"Indicator '{id}' is not on chart {chart.Id} (see vdr_indicators).");
        if (item.Series.Length == 0) throw new McpToolException(CustomCatalog.NameOf(id) is not null ? item.Note! : $"'{item.Name}' is visual only: {item.Note}");
        if (!ChartInterval.TryParse(chart.Interval, out var iv, out _)) throw new McpToolException("Bad chart interval.");
        if (iv.IsTickBased) throw new McpToolException(McpMarket.TickIntervalMessage);
        var inst = Instrument.ByUiName(chart.Symbol);
        var mode = chart.Mode.Equals("RTH", StringComparison.OrdinalIgnoreCase) ? SessionMode.Rth : SessionMode.Eth;
        count = Math.Clamp(count, 1, MaxRows);
        var cutoff = McpMarket.ClosedCutoffSec(nowUs);
        if (m1.Length == 0) return new(id, item.Name, iv.Label, []);

        // okno minut: od rozgrzewki do granicy (minuty z przyszłości nie wchodzą do obliczeń w ogóle)
        int Lb(long s) { int lo = 0, hi = m1.Length; while (lo < hi) { var mid = (lo + hi) >>> 1; if (m1[mid].Time < s) lo = mid + 1; else hi = mid; } return lo; }
        var anchor = Math.Min(cutoff, m1[^1].Time + 60);
        var ivSec = (long)iv.Minutes * 60;
        var outFrom = fromSec ?? anchor - (long)count * ivSec * 3 - 8 * 86400L;
        var end = Lb(toSec is { } to ? Math.Min(cutoff, to + ivSec) : cutoff);
        var start = Lb(outFrom - 35 * 86400L);
        if (id.StartsWith("cvwap", StringComparison.Ordinal) && chart.Va?.CustomVwaps.FirstOrDefault(v => "cvwap" + v.Id == id) is { } cvw) start = Math.Min(start, Lb(cvw.LeftSec));
        if (end <= start) return new(id, item.Name, iv.Label, []);
        var w = m1[start..end];
        var c = Aggregator.Aggregate(w, iv, mode, inst);
        if (c.Length == 0) return new(id, item.Name, iv.Label, []);
        var first = start == 0 ? 0 : 1;
        var last = c.Length - 1;
        if (c[last].Time >= cutoff) last--;
        if (last < first) return new(id, item.Name, iv.Label, []);

        var series = new Dictionary<string, double?[]>();
        double?[] Arr(string n) => series[n] = new double?[c.Length];
        double? N(double v) => double.IsFinite(v) ? Math.Round(v, 4) : null;
        if (CustomCatalog.NameOf(id) is { } cname)
        {
            // świece od first do last (ostatnia zamknięta przed czasem replaya) — wskaźnik nie widzi niczego dalej; delta z tych samych minut
            var e = catalog!.Find(cname)!;
            var st = (chart.Indicators ?? new IndicatorSettings()).CustomState(id);
            var cc = c[first..(last + 1)];
            var run = new CustomRun(e.Result, st?.Inputs);
            var o = run.Update(cc, cc.Length, "mcp", inst.UiName, inst.TickSize, () => CandleFlow.Compute(cc, cc.Length, w, firstTickSec, iv, mode, inst, null))
                ?? throw new McpToolException($"'{item.Name}' stopped: {run.Error}");
            for (var li = 0; li < Math.Min(item.Series.Length, o.Lines.Count); li++)
            {
                var a = Arr(item.Series[li]);
                for (var k = 0; k < cc.Length; k++) a[first + k] = N(o.Lines[li][k]);
            }
        }
        else switch (id)
        {
            case IndicatorRegistry.Volume:
                { var a = Arr("volume"); for (var i = 0; i <= last; i++) a[i] = c[i].Volume; break; }
            case IndicatorRegistry.Delta:
            case IndicatorRegistry.Cvd:
                {
                    var ind = chart.Indicators ?? new IndicatorSettings();
                    var (d, cv) = DeltaSeries.Compute(c, first, last, w, firstTickSec, iv, mode, inst, ind.Reset, null);
                    if (id == IndicatorRegistry.Delta)
                    {
                        var a = Arr("delta"); var h = Arr("delta_high"); var l = Arr("delta_low");
                        for (var k = 0; k < d.Length; k++) if (d[k].Has) { a[first + k] = d[k].Delta; h[first + k] = d[k].High; l[first + k] = d[k].Low; }
                    }
                    else
                    {
                        var o = Arr("cvd_open"); var h = Arr("cvd_high"); var l = Arr("cvd_low"); var cl = Arr("cvd_close");
                        for (var k = 0; k < cv.Length; k++) if (cv[k].Has) { o[first + k] = cv[k].Open; h[first + k] = cv[k].High; l[first + k] = cv[k].Low; cl[first + k] = cv[k].Close; }
                        if (ind.CvdMa) { var ma = DeltaSeries.Sma(cv, Math.Max(1, ind.CvdMaPeriod)); var m = Arr("cvd_ma"); for (var k = 0; k < ma.Length; k++) m[first + k] = N(ma[k]); }
                    }
                    break;
                }
            default:
                {
                    VwapSettings cfg; var anchored = false; var from = first;
                    if (id.StartsWith("cvwap", StringComparison.Ordinal))
                    {
                        var cw = chart.Va!.CustomVwaps.First(v => "cvwap" + v.Id == id);
                        cfg = cw.Cfg; anchored = true;
                        from = Array.FindIndex(c, x => x.Time >= cw.LeftSec);
                        if (from < 0 || from > last) return new(id, item.Name, iv.Label, []);
                    }
                    else cfg = chart.Va!.Vwaps[int.Parse(id[4..], CultureInfo.InvariantCulture) - 1];
                    var r = VaVwap.Compute(c, from, last, cfg, anchored);
                    var v = Arr("vwap"); var sd = Arr("std");
                    var bands = VwapSettings.BandMultipliers.Select((m, i) => (m, i)).Where(x => x.i < cfg.BandOn.Length && cfg.BandOn[x.i]).ToList();
                    var bu = bands.Select(b => Arr("upper_" + b.m.ToString(CultureInfo.InvariantCulture))).ToList();
                    var bl = bands.Select(b => Arr("lower_" + b.m.ToString(CultureInfo.InvariantCulture))).ToList();
                    for (var i = from; i <= last; i++)
                    {
                        v[i] = N(r.At(i)); sd[i] = N(r.Dev[i - from]);
                        for (var b = 0; b < bands.Count; b++) { var x = r.Bands(i, bands[b].m); bl[b][i] = N(x[0]); bu[b][i] = N(x[1]); }
                    }
                    break;
                }
        }

        var rows = new List<Row>();
        for (var i = first; i <= last; i++)
        {
            if (fromSec is { } fs && c[i].Time < fs) continue;
            if (toSec is { } ts && c[i].Time > ts) continue;
            var forming = iv.IsDays ? i == c.Length - 1 && cutoff - c[i].Time < 86400 : c[i].Time + ivSec > cutoff;
            rows.Add(new Row(McpMarket.Utc(c[i].Time), McpMarket.Local(c[i].Time), forming ? true : null, series.ToDictionary(kv => kv.Key, kv => kv.Value[i])));
        }
        rows = fromSec is null ? rows.TakeLast(count).ToList() : rows.Take(count).ToList();
        return new(id, item.Name, iv.Label, rows);
    }
}
