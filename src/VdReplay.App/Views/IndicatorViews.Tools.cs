using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>Zębatki wskaźników Profile levels i Flow map (zwijane sekcje; ustawienia w <see cref="IndicatorSettings"/>).</summary>
internal static partial class IndicatorViews
{
    // ───────────────────────── Profile levels ─────────────────────────
    private static readonly (LevelColor C, string L)[] LevelColors =
    [
        (LevelColor.PrevDay, "Previous day"), (LevelColor.PrevWeek, "Previous week"), (LevelColor.CurDay, "Current day"), (LevelColor.CurWeek, "Current week"),
        (LevelColor.Composite, "Composite"), (LevelColor.Naked, "Naked POCs"), (LevelColor.PrevRth, "Previous RTH"), (LevelColor.CurRth, "Current RTH"),
        (LevelColor.Overnight, "Overnight"), (LevelColor.PrevOvernight, "Previous overnight"), (LevelColor.Custom, "Custom"),
    ];

    private static void LevelsSettings(SettingsKit k, IndicatorSettings ind)
    {
        var s = ind.ProfileLevels;
        k.Fold("Profiles", () =>
        {
            k.SwitchRow("Previous day", () => s.PrevDay, v => s.PrevDay = v);
            k.SwitchRow("Previous week", () => s.PrevWeek, v => s.PrevWeek = v);
            k.SwitchRow("Current day", () => s.CurDay, v => s.CurDay = v);
            k.SwitchRow("Current week", () => s.CurWeek, v => s.CurWeek = v);
            k.SwitchRow("Composite", () => s.Composite, v => s.Composite = v);
            k.Row("Composite days", k.Num(() => s.CompositeDays, v => s.CompositeDays = v, "days"));
            k.SwitchRow("Composite includes today", () => s.CompositeToday, v => s.CompositeToday = v);
        });
        k.Fold("Sessions", () =>
        {
            k.SwitchRow("Previous cash session (RTH)", () => s.PrevRth, v => s.PrevRth = v);
            k.SwitchRow("Current cash session (RTH)", () => s.CurRth, v => s.CurRth = v);
            k.SwitchRow("Overnight", () => s.Overnight, v => s.Overnight = v);
            k.SwitchRow("Previous overnight", () => s.PrevOvernight, v => s.PrevOvernight = v);
        });
        k.Fold("Custom", () =>
        {
            k.SwitchRow("Custom session", () => s.Custom, v => s.Custom = v);
            k.Row("Name", k.TextField(() => s.CustomName, v => s.CustomName = v, 90, 8));
            k.Row("From", k.Time(() => s.CustomFromMin, v => s.CustomFromMin = v));
            k.Row("To", k.Time(() => s.CustomToMin, v => s.CustomToMin = v));
            k.SwitchRow("Also the previous one", () => s.PrevCustom, v => s.PrevCustom = v);
        }, false);
        k.Fold("Levels", () =>
        {
            k.SwitchRow("POC", () => s.ShowPoc, v => s.ShowPoc = v);
            k.SwitchRow("VAH / VAL", () => s.ShowVa, v => s.ShowVa = v);
            k.SwitchRow("Shade value areas", () => s.ShadeVa, v => s.ShadeVa = v);
            k.SwitchRow("HVNs", () => s.ShowHvn, v => s.ShowHvn = v);
            k.SwitchRow("LVNs", () => s.ShowLvn, v => s.ShowLvn = v);
            k.SwitchRow("Naked POCs", () => s.ShowNaked, v => s.ShowNaked = v);
            k.Row("Naked POCs: days back", k.Num(() => s.NakedDays, v => s.NakedDays = v, "days"));
        }, false);
        k.Fold("Nodes", () =>
        {
            k.Row("Strongest per profile", k.Num(() => s.MaxNodes, v => s.MaxNodes = v, "each type"));
            k.Row("Only within", k.Dec(() => s.NodeRangePct, v => s.NodeRangePct = v, "% of price"));
            k.Row("Smoothing", k.Num(() => s.SmoothRows, v => s.SmoothRows = v, "rows"));
            k.Row("Lookback", k.Num(() => s.NodeLook, v => s.NodeLook = v, "rows"));
        }, false);
        k.Fold("Histogram", () =>
        {
            k.SwitchRow("Previous day", () => s.HistPrevDay, v => s.HistPrevDay = v);
            k.SwitchRow("Current day", () => s.HistCurDay, v => s.HistCurDay = v);
            k.SwitchRow("Sessions", () => s.HistSessions, v => s.HistSessions = v);
            k.SwitchRow("Composite (docked right)", () => s.HistComposite, v => s.HistComposite = v);
            k.Row("Session width", k.Num(() => s.HistWidthPct, v => s.HistWidthPct = v, "% of session"));
            k.Row("Composite width", k.Num(() => s.CompWidthPx, v => s.CompWidthPx = v, "px"));
            k.Row("Opacity", k.Num(() => s.HistOpacity, v => s.HistOpacity = v, "%"));
            k.SwitchRow("Shape badge (P / b / D)", () => s.ShowShape, v => s.ShowShape = v);
        }, false);
        k.Fold("Labels", () =>
        {
            k.SwitchRow("Show labels", () => s.ShowLabels, v => s.ShowLabels = v);
            k.SwitchRow("Show prices", () => s.ShowPrices, v => s.ShowPrices = v);
            k.SwitchRow("Show distance from price", () => s.ShowDistance, v => s.ShowDistance = v);
            k.Row("Merge levels within", k.Num(() => s.MergeTicks, v => s.MergeTicks = v, "ticks"));
            k.Row("Highlight within", k.Num(() => s.NearTicks, v => s.NearTicks = v, "ticks"));
            k.SwitchRow("Node labels", () => s.NodeLabels, v => s.NodeLabels = v);
        }, false);
        k.Fold("Draw", () =>
        {
            k.SwitchRow("Lines span the full chart width", () => s.FullWidth, v => s.FullWidth = v);
            k.SwitchRow("Legend", () => s.ShowLegend, v => s.ShowLegend = v);
            k.SwitchRow("Glow on POCs and near-price levels", () => s.Glow, v => s.Glow = v);
        }, false);
        k.Fold("Profile", () =>
        {
            k.Row("Row size", k.Num(() => s.RowTicks, v => s.RowTicks = v, "ticks"));
            k.Row("Value area", k.Num(() => s.ValueAreaPct, v => s.ValueAreaPct = v, "%"));
        }, false);
        k.Fold("Colors", () =>
        {
            foreach (var (c, l) in LevelColors)
            {
                var cc = c;
                k.Row(l, k.ColorSwatch(() => s.ColorOf(cc) ?? ProfileLevelsSettings.DefaultColor(cc), x => s.SetColor(cc, x), () => 100, _ => { }, "TextBrush", showOpacity: false));
            }
        }, false);
        k.Fold("Style", () =>
        {
            k.Row("POC width", k.Num(() => s.PocWidth, v => s.PocWidth = v, "px"));
            k.Row("Line opacity", k.Num(() => s.LineAlpha, v => s.LineAlpha = v, "/ 255"));
            k.Row("Node line opacity", k.Num(() => s.NodeAlpha, v => s.NodeAlpha = v, "/ 255"));
        }, false);
        k.Note("Volume profiles of the previous and current day and week, a composite of the last days and the sessions (cash session and overnight use the instrument's hours; the custom session is From-To in the chart time zone). Each shows its POC, value area and the strongest HVN/LVN; a naked POC is an earlier day's POC that price has not traded at since (up to T in a replay). Tags: pd previous day, pw previous week, d today, w this week, 3D composite, nPOC naked. Levels closer than Merge share one label; levels within Highlight of the price light up. Nothing after T is used in a replay; days from the archive load one by one in the background.");
    }

    // ───────────────────────── Flow map ─────────────────────────
    private static void FlowSettings(SettingsKit k, IndicatorSettings ind)
    {
        var s = ind.FlowMap;
        k.Fold("Session", () =>
        {
            k.Row("Profile shown", k.Dropdown([(FlowSession.Active, "Active (NY in cash hours, else Globex)"), (FlowSession.Globex, "Globex (18:00 to cash open, ET)"), (FlowSession.NewYork, "New York (cash session)")], () => s.Show, v => s.Show = v, 260));
            k.Row("Asia open", k.Time(() => s.AsiaStartMin, v => s.AsiaStartMin = v));
            k.Row("London open", k.Time(() => s.LondonStartMin, v => s.LondonStartMin = v));
        });
        k.Fold("Profile strip", () =>
        {
            k.SwitchRow("Show the strip", () => s.ShowStrip, v => s.ShowStrip = v);
            k.Row("Strip width", k.Num(() => s.StripWidth, v => s.StripWidth = v, "px"));
            k.Row("Font size", k.Num(() => s.FontSize, v => s.FontSize = v, "px"));
            k.Row("Number block", k.Num(() => s.RowTicks, v => s.RowTicks = v, "ticks (0 = auto)"));
            k.Row("Bar stretch", k.Num(() => s.BarScale, v => s.BarScale = v, "%"));
            k.SwitchRow("Show numbers", () => s.ShowNumbers, v => s.ShowNumbers = v);
        });
        k.Fold("Outliers", () =>
        {
            k.Row("|Delta| vs average band", k.Dec(() => s.OutlierMult, v => s.OutlierMult = v, "x"));
            k.Row("Band size", k.Dec(() => s.OutlierRowPts, v => s.OutlierRowPts = v, "pts"));
            k.Row("Max groups shown", k.Num(() => s.MaxOutliers, v => s.MaxOutliers = v, "groups"));
            k.SwitchRow("Line across the chart for trapped groups", () => s.OutlierLines, v => s.OutlierLines = v);
            k.Row("Merge same-side bands within", k.Dec(() => s.MergePts, v => s.MergePts = v, "pts"));
            k.Row("Min |delta| of a group", k.Dec(() => s.MinDelta, v => s.MinDelta = v, "contracts"));
            k.Row("Quiet at the session start", k.Num(() => s.QuietMins, v => s.QuietMins = v, "min"));
            k.SwitchRow("Mark the candles behind each group", () => s.MarkCandles, v => s.MarkCandles = v);
            k.Row("Candles dotted per group", k.Num(() => s.MaxContrib, v => s.MaxContrib = v, "candles"));
            k.Row("Min share to mark a candle", k.Num(() => s.MinSharePct, v => s.MinSharePct = v, "%"));
        }, false);
        k.Fold("Levels", () =>
        {
            k.SwitchRow("Show levels", () => s.ShowLevels, v => s.ShowLevels = v);
            k.SwitchRow("Opening ranges (Asia / LDN / NY)", () => s.ShowOr, v => s.ShowOr = v);
            k.Row("Opening range length", k.Num(() => s.OrMins, v => s.OrMins = v, "min"));
            k.SwitchRow("Session opens (marker + line)", () => s.ShowOpens, v => s.ShowOpens = v);
            k.SwitchRow("Session VWAPs (dots)", () => s.ShowVwaps, v => s.ShowVwaps = v);
            k.Row("VWAP dots for the last", k.Num(() => s.VwapDays, v => s.VwapDays = v, "trading days"));
            k.SwitchRow("This week's value (CW)", () => s.ShowCw, v => s.ShowCw = v);
            k.Row("Tag only levels within", k.Dec(() => s.LabRange, v => s.LabRange = v, "pts of price"));
            k.Row("Merge tags closer than", k.Dec(() => s.LabMerge, v => s.LabMerge = v, "pts"));
            k.Row("Plan levels", k.TextField(() => s.PlanLevels, v => s.PlanLevels = v, 260, 200));
        }, false);
        k.Fold("Zones", () =>
        {
            k.SwitchRow("Show zones", () => s.ShowZones, v => s.ShowZones = v);
            k.Row("Zones shown each side of price", k.Num(() => s.ZonesEach, v => s.ZonesEach = v, "zones"));
            k.Row("Min stars to show a zone", k.Num(() => s.MinStars, v => s.MinStars = v, "stars"));
            k.Row("Only zones within", k.Dec(() => s.ZoneRange, v => s.ZoneRange = v, "pts of price"));
            k.Row("Profile row for structure", k.Dec(() => s.RowPts, v => s.RowPts = v, "pts"));
            k.Row("Low-volume row under", k.Dec(() => s.LvaPct, v => s.LvaPct = v, "of both humps"));
            k.Row("Half width of a zone from a line", k.Dec(() => s.LineHalf, v => s.LineHalf = v, "pts"));
            k.Row("Max zone width when merging", k.Dec(() => s.MaxZoneW, v => s.MaxZoneW = v, "pts"));
            k.Row("Absorption: bar |delta| vs 30-bar average", k.Dec(() => s.AbsMult, v => s.AbsMult = v, "x"));
        }, false);
        k.Fold("Tape alerts", () =>
        {
            k.SwitchRow("Tape alerts on", () => s.TapeAlerts, v => s.TapeAlerts = v);
            k.SwitchRow("Show marks on the candles", () => s.ShowMarks, v => s.ShowMarks = v);
            k.SwitchRow("Sound on a new mark while playing", () => s.TapeSound, v => s.TapeSound = v);
            k.Row("Only at zones with at least", k.Num(() => s.AlertStars, v => s.AlertStars = v, "stars"));
            k.Row("...or when the zone is a session extreme", k.Num(() => s.ExtremeStars, v => s.ExtremeStars = v, "stars"));
            k.Row("Signals needed on one bar", k.Num(() => s.SigMin, v => s.SigMin = v, "of 4"));
            k.Row("Exhaustion: extreme tick vs bar's average level", k.Dec(() => s.ExhRatio, v => s.ExhRatio = v, "x"));
            k.Row("Delta flip: |bar delta| vs 30-bar average", k.Dec(() => s.FlipMult, v => s.FlipMult = v, "x"));
            k.Row("Zones wider than this signal only at the far edge", k.Dec(() => s.WideZone, v => s.WideZone = v, "pts"));
            k.Row("Far-edge band", k.Dec(() => s.EdgePts, v => s.EdgePts = v, "pts"));
        }, false);
        k.Fold("Strength meter", () =>
        {
            k.SwitchRow("Show the strength meter", () => s.ShowMeter, v => s.ShowMeter = v);
            k.Row("Closed 1-min bars scored", k.Num(() => s.MeterBars, v => s.MeterBars = v, "bars"));
            k.Row("Effort: bar delta vs 30-bar average", k.Dec(() => s.MeterMult, v => s.MeterMult = v, "x"));
        }, false);
        k.Fold("Plan coach", () =>
        {
            k.SwitchRow("Show the plan coach", () => s.ShowCoach, v => s.ShowCoach = v);
            k.Row("Plan date (trading day, yyyy-MM-dd)", k.TextField(() => s.PlanDate, v => s.PlanDate = v, 110, 10));
            k.Row("Long zone bottom (0 = no long)", k.Dec(() => s.PLongLo, v => s.PLongLo = v, "pts"));
            k.Row("Long zone top", k.Dec(() => s.PLongHi, v => s.PLongHi = v, "pts"));
            k.Row("Long T1", k.Dec(() => s.PLongT1, v => s.PLongT1 = v, "pts"));
            k.Row("Long T2", k.Dec(() => s.PLongT2, v => s.PLongT2 = v, "pts"));
            k.Row("Short trigger (0 = no short)", k.Dec(() => s.PShortTrig, v => s.PShortTrig = v, "pts"));
            k.Row("Short T1", k.Dec(() => s.PShortT1, v => s.PShortT1 = v, "pts"));
            k.Row("Short T2", k.Dec(() => s.PShortT2, v => s.PShortT2 = v, "pts"));
            k.Row("Plan starts (ET)", k.Time(() => s.PStart, v => s.PStart = v));
            k.Row("Plan ends (ET)", k.Time(() => s.PEnd, v => s.PEnd = v));
            k.Row("Max stop distance", k.Dec(() => s.PMaxRisk, v => s.PMaxRisk = v, "pts"));
            k.Row("Stop beyond pullback low / retest high", k.Dec(() => s.PStopPad, v => s.PStopPad = v, "pts"));
            k.Row("Trades allowed in the plan window", k.Num(() => s.PMaxTrades, v => s.PMaxTrades = v, "trades"));
            k.Row("Dollars per point per lot", k.Dec(() => s.PPointValue, v => s.PPointValue = v, "$"));
        }, false);
        k.Fold("Strong flips (test)", () =>
        {
            k.SwitchRow("Show strong flips", () => s.ShowFlips, v => s.ShowFlips = v);
            k.Row("One-sided at least", k.Num(() => s.FlipPct, v => s.FlipPct = v, "%"));
            k.Row("Contracts in the 10 seconds, at least", k.Num(() => s.FlipMin, v => s.FlipMin = v, "contracts"));
        }, false);
        k.Note("A map of where to look, not a signal. The strip shows the Globex (18:00 ET to the cash open) or the cash-session profile of volume with delta: VAH / POC / VAL, delta outlier groups as chips (T = trapped: price moved away against the group) and dots on the candles that built each group. Levels: previous day (cash) O/H/L/C and value, previous week, this week's value, overnight high/low and value, Asia / London / NY initial balances and opening ranges, session opens, session VWAPs and your plan levels (\"27250 LONG, 27000 SHORT T1\"). Zones get one star per source (profile structure, value edges, extremes, order-flow groups), +1 for each hold today (max 2) and +1 for a hold with absorption. Session times are New York time with daylight saving; point-based settings are tuned for NQ/MNQ. Nothing after T is used in a replay; archive days load one by one in the background. Click the strip's header buttons to switch session, rows and font size. Tape alerts: on a closed 1-minute bar at a zone with enough stars, the tape is read for the side being tested (EXH exhaustion, FLIP delta flip, DIV divergence with cumulative delta, ABS absorption); the bar must reach the zone and close back out of it, and wide or single-print zones count only at their far edge. A mark with the ET time lands on the candle; nothing is placed or changed for you. Strength meter: the last closed bars scored on effort, result, pullback hold and CVD with price. Plan coach: type a plan for the replay's trading day and it reports Wait / Go / Hold / Off plan / Done on 5-minute closes; it only describes and never places, changes or cancels orders. Strong flips: 09:30-12:00 ET, 10 seconds of trades that are one-sided on enough contracts get a diamond past the candle; click it for a paper result (stop 15, then trail 20).");
    }
}
