using System.Globalization;
using System.Text;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Ai;

/// <summary>
/// Kontekst darmowego asystenta: wyłącznie tekst — symbol, interwał, czas replaya (PL) i ostatnie świece OHLCV aktywnego wykresu
/// <b>do bieżącego czasu replaya</b> (świece otwarte później są odrzucane — zero przecieku przyszłości). Bez dziennika i notatek.
/// </summary>
public static class AssistantContext
{
    public const int DefaultCandles = 60;

    public const string SystemPrompt =
        "You are a friendly assistant inside a trading replay app (the user trades a historical market bar by bar, the future is hidden). " +
        "Help with classic technical analysis: trend, structure, support and resistance, ranges, candle patterns, volume, simple indicators, risk ideas. " +
        "Each question comes with a CHART CONTEXT block: symbol, interval, replay time and the latest OHLCV candles up to the replay time. " +
        "Use only that data and general knowledge; never claim to know what happened after the replay time. " +
        "Be short and concrete (a few sentences or a short list), answer in the language of the question, give price levels from the data when useful. " +
        "This is education, not financial advice — do not tell the user to buy or sell.";

    /// <summary>Świece otwarte najpóźniej w chwili <paramref name="nowUs"/> (µs UTC), ostatnie <paramref name="max"/>.</summary>
    public static IReadOnlyList<Candle> UpTo(IReadOnlyList<Candle> candles, long nowUs, int max = DefaultCandles)
    {
        var nowSec = Math.DivRem(nowUs, 1_000_000L, out var r) - (r < 0 ? 1 : 0);
        var list = new List<Candle>(max);
        for (var i = candles.Count - 1; i >= 0 && list.Count < max; i--)
            if (candles[i].Time <= nowSec) list.Add(candles[i]);
        list.Reverse();
        return list;
    }

    /// <summary>Blok tekstu kontekstu (czasy świec w strefie wykresu usera; ostatnia oznaczona jako „forming”, gdy jeszcze trwa).</summary>
    public static string Build(string symbol, ChartInterval interval, long nowUs, IReadOnlyList<Candle> candles, int max = DefaultCandles, int priceDecimals = 2)
    {
        var inv = CultureInfo.InvariantCulture;
        var c = UpTo(candles, nowUs, max);
        var nowPl = Pl(nowUs / 1_000_000L);
        var sb = new StringBuilder();
        sb.Append("CHART CONTEXT\n");
        sb.Append("Symbol: ").Append(symbol).Append('\n');
        sb.Append("Interval: ").Append(interval.Label).Append('\n');
        sb.Append("Replay time: ").Append(MarketTime.Epoch.AddSeconds(nowUs / 1_000_000L).ToString("yyyy-MM-dd HH:mm:ss", inv)).Append(" UTC = ")
          .Append(nowPl.ToString("yyyy-MM-dd HH:mm:ss", inv)).Append(' ').Append(MarketTime.IanaOf(MarketTime.Display)).Append('\n');
        if (c.Count == 0) { sb.Append("No candles loaded yet.\n"); return sb.ToString(); }
        sb.Append($"Last {c.Count} candles (time " + MarketTime.DisplayLabel + " = candle open; O H L C V):\n");
        var f = "F" + Math.Clamp(priceDecimals, 0, 6).ToString(inv);
        var lenSec = (long)interval.Minutes * 60;
        for (var i = 0; i < c.Count; i++)
        {
            var k = c[i];
            sb.Append(Pl(k.Time).ToString(interval.IsDays ? "yyyy-MM-dd" : "MM-dd HH:mm", inv)).Append(' ')
              .Append(k.Open.ToString(f, inv)).Append(' ').Append(k.High.ToString(f, inv)).Append(' ')
              .Append(k.Low.ToString(f, inv)).Append(' ').Append(k.Close.ToString(f, inv)).Append(' ').Append(k.Volume.ToString(inv));
            if (i == c.Count - 1 && !interval.IsDays && k.Time + lenSec > nowUs / 1_000_000L) sb.Append(" (forming)");
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Pytanie usera z doklejonym kontekstem (wysyłane tylko z bieżącym pytaniem — starsze idą bez kontekstu, żeby nie mnożyć tokenów).</summary>
    public static string Question(string context, string question) => context.TrimEnd() + "\n\nQUESTION\n" + question.Trim();

    private static DateTime Pl(long sec) => TimeZoneInfo.ConvertTimeFromUtc(MarketTime.Epoch.AddSeconds(sec), MarketTime.Display);
}
