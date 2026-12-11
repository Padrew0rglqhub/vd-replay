using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using VdReplay.Core.Charting;

// API wskaźników użytkownika (e6h). Nazwy i kształt wzorowane na wzorzec (TradingPlatform.BusinessLayer.Indicator), żeby zwykły
// wskaźnik przenosił się z drobnymi zmianami. Kod użytkownika widzi WYŁĄCZNIE tę przestrzeń nazw z VdReplay.Core (kontrola w kompilatorze).
namespace VdReplay.Indicators;

/// <summary>Styl linii.</summary>
public enum LineStyle { Solid, Dash, Dot, DashDot, Histogramm, Points, Columns, StepLine }

/// <summary>Cena świecy.</summary>
public enum PriceType { Open, High, Low, Close, Median, Typical, Weighted, Volume = 12, Delta = 100, BuyVolume = 101, SellVolume = 102 }

/// <summary>Rodzaj średniej.</summary>
public enum MaMode { SMA, EMA, SMMA, LWMA }

/// <summary>Powód wywołania OnUpdate: świeca historyczna, zmiana bieżącej świecy, nowa świeca.</summary>
public enum UpdateReason { Unknown, HistoricalBar, NewTick, NewBar }

public sealed class UpdateArgs(UpdateReason reason)
{
    public UpdateReason Reason { get; } = reason;
}

/// <summary>
/// Kolor linii. Kolory nazwane (Color.Red, Color.Orange…) to kolory z palety aplikacji; <see cref="FromArgb(int, int, int)"/> daje dowolny.
/// Domyślny (pusty) kolor linii = niebieski.
/// </summary>
public readonly record struct Color
{
    /// <summary>Klucz koloru palety aplikacji (np. VaPick07) albo null dla koloru ARGB.</summary>
    public string? Key { get; init; }
    public byte A { get; init; }
    public byte R { get; init; }
    public byte G { get; init; }
    public byte B { get; init; }
    public bool IsEmpty => Key is null && A == 0 && R == 0 && G == 0 && B == 0;

    private static Color P(string key) => new() { Key = key, A = 255 };
    public static Color FromArgb(int a, int r, int g, int b) => new() { A = (byte)Math.Clamp(a, 0, 255), R = (byte)Math.Clamp(r, 0, 255), G = (byte)Math.Clamp(g, 0, 255), B = (byte)Math.Clamp(b, 0, 255) };
    public static Color FromArgb(int r, int g, int b) => FromArgb(255, r, g, b);

    public static Color Empty => default;
    public static Color Transparent => new() { Key = "Transparent" };
    public static Color Blue => P("VaPick01");
    public static Color Aqua => P("VaPick02");
    public static Color Cyan => P("VaPick02");
    public static Color Teal => P("VaPick03");
    public static Color Green => P("VaPick04");
    public static Color Lime => P("VaPick04");
    public static Color YellowGreen => P("VaPick05");
    public static Color Orange => P("VaPick06");
    public static Color Red => P("VaPick07");
    public static Color Pink => P("VaPick08");
    public static Color Magenta => P("VaPick09");
    public static Color Purple => P("VaPick09");
    public static Color Violet => P("VaPick10");
    public static Color Indigo => P("VaPick11");
    public static Color Brown => P("VaPick12");
    public static Color White => P("VaPick13");
    public static Color Gray => P("VaPick14");
    public static Color DarkGreen => P("VaPick15");
    public static Color DarkRed => P("VaPick16");
    public static Color Yellow => P("Poc");
    // najczęstsze nazwy z wbudowanych wskaźników wzorzec (przybliżenie paletą)
    public static Color DodgerBlue => Blue;
    public static Color CadetBlue => Teal;
    public static Color IndianRed => DarkRed;
    public static Color MediumVioletRed => Pink;
    public static Color Gold => Yellow;
}

/// <summary>
/// Parametr w ustawieniach wskaźnika (zębatka w legendzie). Jak: nazwa, kolejność, min, max, krok, miejsca po przecinku; variants = pary
/// „etykieta, wartość” (lista rozwijana). Obsługiwane typy pól/własności: int, double, bool, string, enum.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class InputParameterAttribute(string name = "", int sortIndex = 0, double minimum = int.MinValue, double maximum = int.MaxValue,
    double increment = 0.01, int decimalPlaces = 2, object[]? variants = null) : Attribute
{
    public string Name { get; } = name;
    public int SortIndex { get; } = sortIndex;
    public double Minimum { get; } = minimum;
    public double Maximum { get; } = maximum;
    public double Increment { get; } = increment;
    public int DecimalPlaces { get; } = decimalPlaces;
    public object[]? Variants { get; } = variants;
}

/// <summary>Linia wskaźnika (AddLineSeries). Wartości per świeca; NaN = brak (przerwa w linii).</summary>
public sealed class LineSeries
{
    internal double[] Values = [];
    public string Name { get; set; } = "";
    public Color Color { get; set; }
    public int Width { get; set; } = 1;
    public LineStyle Style { get; set; }
    public bool Visible { get; set; } = true;
    /// <summary>Od której świecy (indeks od początku) rysować; wcześniejsze wartości są liczone, ale niewidoczne.</summary>
    public int DrawBegin { get; set; }
}

/// <summary>Stały poziom (AddLineLevel), np. 70/30 dla RSI albo 0.</summary>
public sealed class LineLevel
{
    public double Level { get; set; }
    public string Name { get; set; } = "";
    public Color Color { get; set; }
    public int Width { get; set; } = 1;
    public LineStyle Style { get; set; } = LineStyle.Dot;
    public bool Visible { get; set; } = true;
}

/// <summary>
/// Klasa bazowa wskaźnika — jak Indicator. W konstruktorze: Name, opis, linie (AddLineSeries), poziomy, SeparateWindow.
/// OnInit raz przed pierwszą świecą, OnUpdate dla każdej świecy od najstarszej. Offset 0 = świeca liczona teraz, 1 = poprzednia…
/// Świec z przyszłości (po czasie replaya) wskaźnik nie widzi: Count kończy się na bieżącej świecy, ujemny offset daje NaN.
/// </summary>
public abstract class Indicator
{
    private readonly List<LineSeries> _lines = [];
    private readonly List<LineLevel> _levels = [];
    private readonly List<Indicator> _nested = [];
    internal Bars? Data;
    internal int Cur = -1;
    private readonly Dictionary<(string, int, PriceType), Helper> _helper = [];

    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>true = własne podokno pod wykresem, false = na wykresie ceny. Jak domyślnie true.</summary>
    public bool SeparateWindow { get; set; } = true;
    /// <summary>Nazwa rynku (NQ, ES, MGC).</summary>
    public string Symbol => Data?.Symbol ?? "";
    /// <summary>Wielkość ticka rynku.</summary>
    public double TickSize => Data?.TickSize ?? 0;

    public LineSeries[] LinesSeries => [.. _lines];
    public LineLevel[] LinesLevels => [.. _levels];
    /// <summary>Liczba świec dostępnych w tej chwili (od najstarszej do bieżącej włącznie).</summary>
    public int Count => Cur + 1;

    protected virtual void OnInit() { }
    protected virtual void OnUpdate(UpdateArgs args) { }

    // ───────── linie ─────────
    public LineSeries AddLineSeries(string lineName = "", Color lineColor = default, int lineWidth = 1, LineStyle lineStyle = LineStyle.Solid)
    {
        var s = new LineSeries { Name = string.IsNullOrEmpty(lineName) ? "Line_" + (_lines.Count + 1) : lineName, Color = lineColor.IsEmpty ? Color.Blue : lineColor, Width = Math.Clamp(lineWidth, 1, 10), Style = lineStyle };
        _lines.Add(s);
        return s;
    }

    public LineLevel AddLineLevel(double level, string levelName = "", Color levelColor = default, int levelWidth = 1, LineStyle levelStyle = LineStyle.Dot)
    {
        var l = new LineLevel { Level = level, Name = levelName, Color = levelColor.IsEmpty ? Color.Gray : levelColor, Width = Math.Clamp(levelWidth, 1, 10), Style = levelStyle };
        _levels.Add(l);
        return l;
    }

    /// <summary>Wartość linii dla świecy (offset 0 = bieżąca). Zapis w przyszłość (offset &lt; 0) albo przed pierwszą świecę jest pomijany.</summary>
    public void SetValue(double value, int lineIndex = 0, int offset = 0)
    {
        if (lineIndex < 0 || lineIndex >= _lines.Count) throw new ArgumentOutOfRangeException(nameof(lineIndex), $"Line {lineIndex} does not exist (this indicator has {_lines.Count} line(s)). Add it with AddLineSeries.");
        var i = Cur - offset;
        var v = _lines[lineIndex].Values;
        if (offset < 0 || i < 0 || i >= v.Length) return;
        v[i] = value;
    }

    /// <summary>Wartość linii (offset 0 = bieżąca świeca); NaN poza zakresem.</summary>
    public double GetValue(int offset = 0, int lineIndex = 0)
    {
        if (lineIndex < 0 || lineIndex >= _lines.Count) return double.NaN;
        var i = Cur - offset;
        var v = _lines[lineIndex].Values;
        return offset < 0 || i < 0 || i >= v.Length ? double.NaN : v[i];
    }

    /// <summary>Wskaźnik w środku (np. Core.Indicators.BuiltIn.EMA(20)) — liczy się razem z tym, przed każdym jego OnUpdate.</summary>
    public void AddIndicator(Indicator indicator)
    {
        ArgumentNullException.ThrowIfNull(indicator);
        if (indicator == this || _nested.Contains(indicator)) return;
        _nested.Add(indicator);
        if (Data is not null) indicator.Attach(Data);
    }

    public void RemoveIndicator(Indicator indicator) => _nested.Remove(indicator);

    // ───────── dane ─────────
    private bool At(int offset, out int i) { i = Cur - offset; return Data is not null && offset >= 0 && i >= 0 && i <= Cur && i < Data.Count; }

    public double Open(int offset = 0) => At(offset, out var i) ? Data!.Candles[i].Open : double.NaN;
    public double High(int offset = 0) => At(offset, out var i) ? Data!.Candles[i].High : double.NaN;
    public double Low(int offset = 0) => At(offset, out var i) ? Data!.Candles[i].Low : double.NaN;
    public double Close(int offset = 0) => At(offset, out var i) ? Data!.Candles[i].Close : double.NaN;
    public double Volume(int offset = 0) => At(offset, out var i) ? Data!.Candles[i].Volume : double.NaN;
    public double Median(int offset = 0) => (High(offset) + Low(offset)) / 2;
    public double Typical(int offset = 0) => (High(offset) + Low(offset) + Close(offset)) / 3;
    public double Weighted(int offset = 0) => (High(offset) + Low(offset) + 2 * Close(offset)) / 4;
    /// <summary>Początek świecy (UTC); DateTime.MinValue poza zakresem.</summary>
    public DateTime Time(int offset = 0) => At(offset, out var i) ? DateTime.UnixEpoch.AddSeconds(Data!.Candles[i].Time) : DateTime.MinValue;
    /// <summary>Delta świecy (wolumen kupna agresora − sprzedaży) z ticków; NaN, gdy dla świecy nie ma danych tickowych.</summary>
    public double Delta(int offset = 0) => BuyVolume(offset) - SellVolume(offset);
    public double BuyVolume(int offset = 0) => At(offset, out var i) && Data!.Flow() is { } f ? f.Buy[i] : double.NaN;
    public double SellVolume(int offset = 0) => At(offset, out var i) && Data!.Flow() is { } f ? f.Sell[i] : double.NaN;

    public double GetPrice(PriceType price, int offset = 0) => price switch
    {
        PriceType.Open => Open(offset), PriceType.High => High(offset), PriceType.Low => Low(offset), PriceType.Close => Close(offset),
        PriceType.Median => Median(offset), PriceType.Typical => Typical(offset), PriceType.Weighted => Weighted(offset), PriceType.Volume => Volume(offset),
        PriceType.Delta => Delta(offset), PriceType.BuyVolume => BuyVolume(offset), PriceType.SellVolume => SellVolume(offset), _ => double.NaN,
    };

    // ───────── pomocnicze (liczone z danych do bieżącej świecy) ─────────
    /// <summary>Średnia prosta z <paramref name="period"/> świec kończących się na offsecie; NaN, gdy świec za mało.</summary>
    protected double Sma(int period, PriceType price = PriceType.Close, int offset = 0)
    {
        if (period < 1 || Count - offset < period || offset < 0) return double.NaN;
        double s = 0;
        for (var k = 0; k < period; k++) s += GetPrice(price, offset + k);
        return s / period;
    }

    /// <summary>Najwyższa wartość z <paramref name="period"/> świec (domyślnie High).</summary>
    protected double Highest(int period, PriceType price = PriceType.High, int offset = 0)
    {
        if (period < 1 || Count - offset < period || offset < 0) return double.NaN;
        var m = double.MinValue;
        for (var k = 0; k < period; k++) m = Math.Max(m, GetPrice(price, offset + k));
        return m;
    }

    /// <summary>Najniższa wartość z <paramref name="period"/> świec (domyślnie Low).</summary>
    protected double Lowest(int period, PriceType price = PriceType.Low, int offset = 0)
    {
        if (period < 1 || Count - offset < period || offset < 0) return double.NaN;
        var m = double.MaxValue;
        for (var k = 0; k < period; k++) m = Math.Min(m, GetPrice(price, offset + k));
        return m;
    }

    /// <summary>True range świecy: max(High, poprzednie Close) − min(Low, poprzednie Close).</summary>
    protected double TrueRange(int offset = 0)
    {
        var pc = Close(offset + 1);
        return double.IsNaN(pc) ? High(offset) - Low(offset) : Math.Max(High(offset), pc) - Math.Min(Low(offset), pc);
    }

    /// <summary>ATR = średnia prosta z true range.</summary>
    protected double Atr(int period, int offset = 0)
    {
        if (period < 1 || Count - offset < period || offset < 0) return double.NaN;
        double s = 0;
        for (var k = 0; k < period; k++) s += TrueRange(offset + k);
        return s / period;
    }

    /// <summary>Średnia wykładnicza (k = 2/(period+1), start od pierwszej ceny; pierwsze period−1 świec = NaN). Liczona przyrostowo i zapamiętana per (period, cena).</summary>
    protected double Ema(int period, PriceType price = PriceType.Close, int offset = 0)
    {
        if (period < 1 || offset < 0 || Cur - offset < 0 || Data is null) return double.NaN;
        var arr = Series("ema", period, price);
        var i = Cur - offset;
        return i + 1 < period ? double.NaN : arr[i];
    }

    /// <summary>Tablica pomocnicza EMA: wartości 0..Cur; świece przed bieżącą liczone raz, bieżąca przy każdym wywołaniu (NewTick nie kumuluje).</summary>
    private double[] Series(string kind, int period, PriceType price)
    {
        var key = (kind, period, price);
        if (!_helper.TryGetValue(key, out var h)) { h = new Helper(new double[Data!.Count]); Array.Fill(h.A, double.NaN); _helper[key] = h; }
        var a = h.A;
        var k = 2.0 / (period + 1);
        for (var i = Math.Min(h.Done + 1, Cur); i <= Cur; i++)
        {
            var p = GetPrice(price, Cur - i);
            a[i] = i == 0 || double.IsNaN(a[i - 1]) ? p : k * p + (1 - k) * a[i - 1];
        }
        h.Done = Math.Max(h.Done, Cur - 1);
        return a;
    }

    private sealed class Helper(double[] a) { public double[] A = a; public int Done = -1; }

    // ───────── silnik (wewnętrzne) ─────────
    internal void Attach(Bars data)
    {
        Data = data; Cur = -1; _helper.Clear();
        foreach (var l in _lines) { l.Values = new double[data.Count]; Array.Fill(l.Values, double.NaN); }
        foreach (var n in _nested) n.Attach(data);
    }

    internal void Grow(Bars data)
    {
        Data = data;
        foreach (var l in _lines) l.Values = Extend(l.Values, data.Count);
        foreach (var h in _helper.Values) h.A = Extend(h.A, data.Count);
        foreach (var n in _nested) n.Grow(data);
    }

    private static double[] Extend(double[] a, int n)
    {
        if (a.Length >= n) return a;
        var b = new double[n]; Array.Fill(b, double.NaN); Array.Copy(a, b, a.Length); return b;
    }

    internal void RunInit() { OnInit(); foreach (var n in _nested.ToList()) n.RunInit(); }

    internal void RunUpdate(int index, UpdateReason reason)
    {
        foreach (var n in _nested.ToList()) n.RunUpdate(index, reason);
        Cur = index;
        OnUpdate(new UpdateArgs(reason));
    }

    internal IReadOnlyList<Indicator> Nested => _nested;
}

/// <summary>Wskaźniki wbudowane do użycia w środku własnego.</summary>
public static class Core
{
    public static IndicatorFactory Indicators { get; } = new();
}

public sealed class IndicatorFactory
{
    public BuiltInIndicators BuiltIn { get; } = new();
}

public sealed class BuiltInIndicators
{
    public Indicator SMA(int period, PriceType priceType = PriceType.Close) => new MaIndicator(MaMode.SMA, period, priceType);
    public Indicator EMA(int period, PriceType priceType = PriceType.Close) => new MaIndicator(MaMode.EMA, period, priceType);
    public Indicator MA(int period, PriceType priceType, MaMode maMode) => new MaIndicator(maMode, period, priceType);
    public Indicator ATR(int period) => new AtrIndicator(period);
    public Indicator Highest(int period, PriceType priceType = PriceType.High) => new ExtremeIndicator(true, period, priceType);
    public Indicator Lowest(int period, PriceType priceType = PriceType.Low) => new ExtremeIndicator(false, period, priceType);
}

internal sealed class MaIndicator : Indicator
{
    private readonly MaMode _mode; private readonly int _period; private readonly PriceType _price;
    public MaIndicator(MaMode mode, int period, PriceType price)
    {
        _mode = mode; _period = Math.Max(1, period); _price = price;
        Name = mode + " " + _period; SeparateWindow = false;
        AddLineSeries(mode.ToString(), Color.Blue);
    }

    protected override void OnUpdate(UpdateArgs args)
    {
        switch (_mode)
        {
            case MaMode.EMA: SetValue(Ema(_period, _price)); break;
            case MaMode.SMMA:
                {
                    if (Count < _period) { SetValue(double.NaN); return; }
                    var prev = GetValue(1);
                    SetValue(double.IsNaN(prev) ? Sma(_period, _price) : (prev * (_period - 1) + GetPrice(_price)) / _period);
                    break;
                }
            case MaMode.LWMA:
                {
                    if (Count < _period) { SetValue(double.NaN); return; }
                    double s = 0, w = 0;
                    for (var k = 0; k < _period; k++) { var wk = _period - k; s += GetPrice(_price, k) * wk; w += wk; }
                    SetValue(s / w);
                    break;
                }
            default: SetValue(Sma(_period, _price)); break;
        }
    }
}

internal sealed class AtrIndicator : Indicator
{
    private readonly int _period;
    public AtrIndicator(int period) { _period = Math.Max(1, period); Name = "ATR " + _period; AddLineSeries("ATR", Color.Orange); }
    protected override void OnUpdate(UpdateArgs args) => SetValue(Atr(_period));
}

internal sealed class ExtremeIndicator : Indicator
{
    private readonly bool _high; private readonly int _period; private readonly PriceType _price;
    public ExtremeIndicator(bool high, int period, PriceType price) { _high = high; _period = Math.Max(1, period); _price = price; SeparateWindow = false; AddLineSeries(high ? "Highest" : "Lowest"); }
    protected override void OnUpdate(UpdateArgs args) => SetValue(_high ? Highest(_period, _price) : Lowest(_period, _price));
}

/// <summary>Świece dla wskaźnika (tylko do czasu replaya) + leniwie liczony wolumen kupna/sprzedaży agresora.</summary>
internal sealed class Bars(Candle[] candles, int count, string symbol, double tickSize, Func<(double[] Buy, double[] Sell)?>? flow)
{
    private (double[] Buy, double[] Sell)? _flow;
    private bool _flowDone;
    public Candle[] Candles { get; } = candles;
    public int Count { get; } = count;
    public string Symbol { get; } = symbol;
    public double TickSize { get; } = tickSize;
    public (double[] Buy, double[] Sell)? Flow()
    {
        if (!_flowDone) { _flowDone = true; _flow = flow?.Invoke(); }
        return _flow;
    }
}

/// <summary>Strażnik czasu: kompilator wstawia <see cref="Tick"/> na początku każdej pętli i metody kodu użytkownika.
/// Po przekroczeniu limitu każde kolejne wywołanie rzuca (złapanie wyjątku w pętli nic nie da). Nie dla kodu użytkownika.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VdrGuard
{
    [ThreadStatic] private static long _deadline;
    [ThreadStatic] private static bool _tripped;

    internal static void Begin(int limitMs) { _tripped = false; _deadline = limitMs <= 0 ? long.MaxValue : Stopwatch.GetTimestamp() + limitMs * Stopwatch.Frequency / 1000; }
    internal static void End() { _deadline = 0; _tripped = false; }
    internal static bool Tripped => _tripped;

    public static void Tick()
    {
        if (_tripped || (_deadline != 0 && Stopwatch.GetTimestamp() > _deadline)) { _tripped = true; throw new IndicatorTimeoutException(); }
        RuntimeHelpers.EnsureSufficientExecutionStack();
    }
}

public sealed class IndicatorTimeoutException() : Exception("The indicator took too long (time limit) and was switched off.");
