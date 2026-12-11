namespace VdReplay.Core.Theming;

/// <summary>Jeden wiersz edytora Appearance: klucz palety, grupa i ludzka nazwa (ten sam klucz może wystąpić w kilku grupach).</summary>
public sealed record ThemeKeyInfo(string Key, string Group, string Label, string Hint = "");

/// <summary>Opis kluczy palety dla edytora motywów: grupy w kolejności i zrozumiałe nazwy.</summary>
public static class ThemeKeys
{
    public static readonly string[] Groups =
    [
        "Background and panels", "Text", "Accent", "Candles and volume", "Buy / sell and delta", "Grid and axes",
        "Footprint and profiles", "Trade panel, positions, SL / TP", "Warnings", "Drawing defaults and color grid", "TPO heat map", "Order book heat map", "DOM Surface", "Dashboard and statistics",
    ];

    public static readonly ThemeKeyInfo[] All = Build();

    private static ThemeKeyInfo[] Build()
    {
        var l = new List<ThemeKeyInfo>
        {
            new("BackColor", Groups[0], "App background", "Window background, top bar"),
            new("PanelColor", Groups[0], "Panels and cards", "Panels, popups, cards"),
            new("InsetColor", Groups[0], "Chart background", "Chart area, input fields"),
            new("ControlColor", Groups[0], "Buttons and fields", "Buttons, price labels on the axis"),
            new("HoverColor", Groups[0], "Hover highlight", "Item under the mouse"),

            new("TextColor", Groups[1], "Main text"),
            new("TextSoftColor", Groups[1], "Secondary text", "Labels, chart axis text"),
            new("MutedColor", Groups[1], "Muted text", "Hints, inactive items"),
            new("OnAccentColor", Groups[1], "Text on accent", "Text on green buttons and labels"),

            new("AccentColor", Groups[2], "Accent", "Selected items, switches, active chart frame"),

            new("CandleUpBodyColor", Groups[3], "Up candle body", "Candle body on the price chart (a chart can override it in Chart settings → Candles)"),
            new("CandleUpBorderColor", Groups[3], "Up candle border", "Candle border on the price chart (a chart can override it in Chart settings → Candles)"),
            new("CandleUpWickColor", Groups[3], "Up candle wick", "Candle wick on the price chart (a chart can override it in Chart settings → Candles)"),
            new("CandleDownBodyColor", Groups[3], "Down candle body", "Candle body on the price chart (a chart can override it in Chart settings → Candles)"),
            new("CandleDownBorderColor", Groups[3], "Down candle border", "Candle border on the price chart (a chart can override it in Chart settings → Candles)"),
            new("CandleDownWickColor", Groups[3], "Down candle wick", "Candle wick on the price chart (a chart can override it in Chart settings → Candles)"),
            new("AccentColor", Groups[3], "Up volume", "Up volume and up CVD candles; same color as Accent"),
            new("DownColor", Groups[3], "Down volume", "Down volume and down CVD candles; also disabled text"),

            new("ImbBuyColor", Groups[4], "Buy", "Buy imbalance, positive delta, buy zones"),
            new("ImbSellColor", Groups[4], "Sell", "Sell imbalance, negative delta, sell zones"),

            new("LineColor", Groups[5], "Grid", "Grid lines and thin dividers"),
            new("LineStrongColor", Groups[5], "Axes and borders", "Axis lines, window and card borders"),

            new("PocColor", Groups[6], "POC", "Point of control"),
            new("VaColor", Groups[6], "Value area"),
            new("FpAskColor", Groups[6], "Footprint ask cells"),
            new("FpBidColor", Groups[6], "Footprint bid cells"),
            new("StatTradesColor", Groups[6], "Time statistics: trades", "Cell background of Trades rows, stronger for larger numbers"),
            new("StatVolumeColor", Groups[6], "Time statistics: volume", "Cell background of Volume, size and percent rows"),

            new("AccentColor", Groups[7], "Take profit, long, profit", "Same color as Accent"),
            new("ImbSellColor", Groups[7], "Stop loss", "Same color as Sell"),
            new("DangerColor", Groups[7], "Loss", "Same color as Errors"),

            new("DangerColor", Groups[8], "Errors and warnings", "Error messages, losses"),
            new("WarnColor", Groups[8], "Caution", "Prop mode: buffer below 25%, daily lock, end-of-hours closes"),
        };
        for (var i = 1; i <= 16; i++)
            l.Add(new($"VaPick{i:00}", Groups[9], $"Color grid {i}", "Quick colors and defaults of new drawings, profiles, levels"));
        l.Add(new("MinotauroExtColor", Groups[9], "Minotauro extension boxes"));
        for (var i = 1; i <= 6; i++)
            l.Add(new($"TpoHeat{i}", Groups[10], $"Heat map step {i}", i == 1 ? "Earliest letters" : i == 6 ? "Latest letters" : ""));
        l.Add(new("DepthLowColor", Groups[11], "Small size", "Heatmap (order book): smallest resting orders"));
        l.Add(new("DepthMid1Color", Groups[11], "Medium size"));
        l.Add(new("DepthMid2Color", Groups[11], "Large size"));
        l.Add(new("DepthHighColor", Groups[11], "Largest size", "Full color at the threshold (auto percentile or manual)"));
        l.Add(new("DepthBidColor", Groups[11], "Bid (separate colors)", "Heatmap with 'Bid and ask: separate colors'"));
        l.Add(new("DepthAskColor", Groups[11], "Ask (separate colors)"));
        l.Add(new("SurfaceHeat1Color", Groups[12], "Heatmap color 1 (smallest)", "DOM Surface panel, Level2 coloring mode: Heatmap"));
        l.Add(new("SurfaceHeat2Color", Groups[12], "Heatmap color 2"));
        l.Add(new("SurfaceHeat3Color", Groups[12], "Heatmap color 3"));
        l.Add(new("SurfaceHeat4Color", Groups[12], "Heatmap color 4"));
        l.Add(new("SurfaceHeat5Color", Groups[12], "Heatmap color 5 (largest)"));
        l.Add(new("AccentColor", Groups[13], "Profit, winning days", "Same color as Accent"));
        l.Add(new("LossColor", Groups[13], "Loss, losing days", "Dashboard and Deep analysis: losses, red bars and calendar days"));
        l.Add(new("BannerColor", Groups[13], "Banner card", "Dashboard banner card background - set it to the banner picture's background"));
        return [.. l];
    }

    /// <summary>Wszystkie klucze palety (bez powtórzeń), w kolejności edytora.</summary>
    public static IEnumerable<string> Keys => All.Select(k => k.Key).Distinct();

    /// <summary>
    /// Kolor, z którego powstaje pędzel palety: <c>XBrush</c> → <c>XColor</c> albo <c>X</c> (np. <c>VaPick01Brush</c> → <c>VaPick01</c>),
    /// <c>AccentEdgeBrush</c> → <c>AccentColor</c> (z kryciem pędzla); null = pędzel spoza motywu.
    /// </summary>
    public static string? ColorKeyOfBrush(string brushKey, ICollection<string> colorKeys)
    {
        if (!brushKey.EndsWith("Brush", StringComparison.Ordinal)) return null;
        var b = brushKey[..^5];
        if (b == "AccentEdge") b = "Accent";
        return colorKeys.Contains(b + "Color") ? b + "Color" : colorKeys.Contains(b) ? b : null;
    }

    /// <summary>Wyszukiwarka: nazwa, podpowiedź, grupa albo surowy klucz zawiera tekst (wielkość liter bez znaczenia).</summary>
    public static bool Matches(ThemeKeyInfo k, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        return k.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || k.Hint.Contains(q, StringComparison.OrdinalIgnoreCase)
            || k.Group.Contains(q, StringComparison.OrdinalIgnoreCase) || k.Key.Contains(q, StringComparison.OrdinalIgnoreCase);
    }
}
