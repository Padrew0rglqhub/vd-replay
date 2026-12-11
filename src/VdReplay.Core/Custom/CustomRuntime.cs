using System.Diagnostics;
using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Indicators;

namespace VdReplay.Core.Custom;

/// <summary>Wartości parametrów [InputParameter] jako tekst niezależny od kultury (zapis w workspace i w MCP).</summary>
public static class CustomInputs
{
    public static string Format(object? v) => v switch
    {
        null => "",
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    /// <summary>Tekst → wartość typu pola; null = nie da się (zostaje wartość domyślna).</summary>
    public static object? Parse(string? s, Type t)
    {
        s = (s ?? "").Trim();
        try
        {
            if (t == typeof(string)) return s;
            if (t == typeof(bool)) return s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" ? true : s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "0" ? false : null;
            if (t.IsEnum) return Enum.TryParse(t, s, true, out var e) && Enum.IsDefined(t, e!) ? e : null;
            if (!double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d)) return null;
            if (t == typeof(int)) return (int)Math.Round(Math.Clamp(d, int.MinValue, int.MaxValue));
            if (t == typeof(double)) return d;
            if (t == typeof(float)) return (float)d;
            if (t == typeof(decimal)) return (decimal)d;
        }
        catch (ArgumentException) { }
        catch (OverflowException) { }
        return null;
    }

    /// <summary>Ustawia parametry egzemplarza (nieznane nazwy i złe wartości pomijane; liczby przycinane do min/max z atrybutu).</summary>
    public static void Apply(Indicator ind, IReadOnlyDictionary<string, string>? inputs)
    {
        if (inputs is null || inputs.Count == 0) return;
        foreach (var m in IndicatorCompiler.InputMembers(ind.GetType()))
        {
            if (!inputs.TryGetValue(m.Name, out var s)) continue;
            var t = IndicatorCompiler.MemberType(m);
            var v = Parse(s, t);
            if (v is null) continue;
            var a = (InputParameterAttribute)Attribute.GetCustomAttribute(m, typeof(InputParameterAttribute))!;
            if (v is int i) v = (int)Math.Clamp(i, Math.Max(int.MinValue, a.Minimum), Math.Min(int.MaxValue, a.Maximum));
            else if (v is double d) v = Math.Clamp(d, a.Minimum, Math.Max(a.Minimum, a.Maximum));
            IndicatorCompiler.Set(m, ind, v);
        }
    }
}

/// <summary>Wynik obliczenia: linie (indeks świecy = indeks w tablicy, tylko [0, Count)) i poziomy.</summary>
public sealed record CustomOutput(IReadOnlyList<double[]> Lines, int Count);

/// <summary>
/// Jeden wskaźnik użytkownika na jednym wykresie. Dostaje świece wyłącznie do czasu replaya (ostatnia = w budowie); liczy przyrostowo:
/// te same świece + nowe = OnUpdate tylko od ostatniej policzonej; inna seria (interwał, rynek, przewinięcie wstecz) = od zera.
/// Wyjątek albo przekroczony limit czasu wyłącza egzemplarz (<see cref="Error"/>) do zmiany kodu albo parametrów.
/// </summary>
public sealed class CustomRun(CompileResult compiled, IReadOnlyDictionary<string, string>? inputs)
{
    /// <summary>Limit czasu jednego wywołania kodu użytkownika (konstruktor, OnInit, OnUpdate) w ms.</summary>
    public static int LimitMs { get; set; } = 500;

    private Indicator? _ind;
    private int _done = -1;
    private long _t0, _tDone;
    private string _key = "";

    public CompileResult Compiled { get; } = compiled;
    public IReadOnlyDictionary<string, string>? Inputs { get; } = inputs;
    /// <summary>Komunikat do legendy: wskaźnik wyłączony (wyjątek / limit czasu). null = działa.</summary>
    public string? Error { get; private set; }
    /// <summary>Liczba wywołań OnUpdate (testy przyrostowości).</summary>
    public long Updates { get; private set; }

    /// <summary>
    /// Liczy wskaźnik na świecach <paramref name="c"/>[0..<paramref name="count"/>). <paramref name="seriesKey"/> = tożsamość serii (rynek, interwał, sesja…);
    /// <paramref name="flow"/> = leniwie liczony wolumen kupna/sprzedaży agresora per świeca (null = brak danych tickowych).
    /// </summary>
    public CustomOutput? Update(Candle[] c, int count, string seriesKey, string symbol, double tickSize, Func<(double[] Buy, double[] Sell)?>? flow)
    {
        if (Error is not null || Compiled.Type is null) return null;
        count = Math.Min(count, c.Length);
        if (count <= 0) return null;
        var bars = new Bars(c, count, symbol, tickSize, flow);
        try
        {
            var reset = _ind is null || seriesKey != _key || _done >= count || _done >= 0 && (c[0].Time != _t0 || c[_done].Time != _tDone);
            int from;
            if (reset)
            {
                _ind = IndicatorCompiler.Create(Compiled.Type, LimitMs);
                CustomInputs.Apply(_ind, Inputs);
                _ind.Attach(bars);
                Call(() => _ind.RunInit());
                _key = seriesKey; _t0 = c[0].Time; _done = -1;
                from = 0;
            }
            else
            {
                _ind!.Grow(bars);
                from = _done;
            }
            for (var i = Math.Max(0, from); i < count; i++)
            {
                var reason = reset ? UpdateReason.HistoricalBar : i == _done ? UpdateReason.NewTick : UpdateReason.NewBar;
                var ind = _ind;
                Call(() => ind.RunUpdate(i, reason));
                Updates++;
            }
            _done = count - 1; _tDone = c[_done].Time;
            return new CustomOutput(_ind.LinesSeries.Select(l => l.Values).ToList(), count);
        }
        catch (Exception ex)
        {
            Fail(ex);
            return null;
        }
    }

    private static void Call(Action a)
    {
        var t = Stopwatch.GetTimestamp();
        VdrGuard.Begin(LimitMs);
        try { a(); }
        finally { VdrGuard.End(); }
        if (LimitMs > 0 && Stopwatch.GetElapsedTime(t).TotalMilliseconds > LimitMs * 2) throw new IndicatorTimeoutException();
    }

    private void Fail(Exception ex)
    {
        ex = IndicatorCompiler.Inner(ex);
        _ind = null; _done = -1;
        Error = ex is IndicatorTimeoutException
            ? $"Switched off: one update took longer than {LimitMs} ms (endless loop?)."
            : ex is InsufficientExecutionStackException ? "Switched off: too deep recursion."
            : "Switched off: " + ex.GetType().Name + " — " + ex.Message + Where(ex);
    }

    /// <summary>„ (line N)” z śladu stosu (PDB osadzony przy kompilacji), gdy błąd padł w kodzie wskaźnika.</summary>
    private static string Where(Exception ex)
    {
        try
        {
            foreach (var f in new StackTrace(ex, true).GetFrames())
                if (f.GetFileName() is { } fn && fn.EndsWith("indicator.cs", StringComparison.OrdinalIgnoreCase) && f.GetFileLineNumber() > 0) return $" (line {f.GetFileLineNumber()})";
        }
        catch (ArgumentException) { }
        return "";
    }
}
