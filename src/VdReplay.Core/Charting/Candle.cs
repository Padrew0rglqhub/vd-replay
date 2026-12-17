using System.Runtime.InteropServices;

namespace VdReplay.Core.Charting;

/// <summary>Świeca wykresu. Time = początek świecy (epoch s UTC).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Candle
{
    public long Time;
    public double Open, High, Low, Close;
    public long Volume;
}

/// <summary>
/// Interwał wykresu: liczba całkowita + jednostka (m = minuty, h = godziny, D = dni handlowe, V = wolumen w kontraktach,
/// T = liczba transakcji). Własne interwały (np. 90m, 2h, 2D, 1000V, 500T) są pełnoprawne tak samo jak presety. Etykieta jest kanoniczna
/// ("120m" i "2h" to ten sam interwał). Interwały V/T nie mają stałej długości w czasie (<see cref="Minutes"/> = 0) — patrz <see cref="TickCandleBuilder"/>.
/// </summary>
public readonly record struct ChartInterval
{
    public const int MaxMinutes = 7 * 24 * 60, MaxDays = 60, MaxTickUnits = 1_000_000;

    public int Value { get; }
    public char Unit { get; }   // 'm' | 'h' | 'D' | 'V' | 'T'

    private ChartInterval(int value, char unit) { Value = value; Unit = unit; }

    public static readonly ChartInterval M1 = new(1, 'm'), M5 = new(5, 'm'), M15 = new(15, 'm'), M30 = new(30, 'm'),
        H1 = new(1, 'h'), H4 = new(4, 'h'), D1 = new(1, 'D');

    public static IReadOnlyList<ChartInterval> Presets { get; } = [M1, M5, M15, M30, H1, H4, D1];

    public bool IsDays => Unit == 'D';
    /// <summary>Świeca zamykana po N kontraktach (V).</summary>
    public bool IsVolume => Unit == 'V';
    /// <summary>Świeca zamykana po N transakcjach (T).</summary>
    public bool IsTicks => Unit == 'T';
    /// <summary>Świece V albo T: budowane z ticków, bez stałej długości w czasie; oś pozioma = numer świecy.</summary>
    public bool IsTickBased => Unit is 'V' or 'T';
    /// <summary>Czasowy (m, h, D) — świeca = stały odcinek czasu.</summary>
    public bool IsTime => !IsTickBased;
    public bool IsPreset => Presets.Contains(this);
    /// <summary>Długość w minutach (dla dni: 1440 × liczba dni — tylko orientacyjnie).</summary>
    public int Minutes => Unit switch { 'h' => Value * 60, 'D' => Value * 1440, 'V' or 'T' => 0, _ => Value };
    public string Label => $"{Value}{Unit}";
    public override string ToString() => Label;

    /// <summary>Parsuje "2m", "90m", "3h", "2D", "1000V", "500T" (jednostki m, h, D, V, T; dowolna dodatnia liczba całkowita w limicie).</summary>
    /// <summary>Jak <see cref="TryParse"/>, ale z wyjątkiem przy błędzie (dla kodu, który zna poprawną etykietę).</summary>
    public static ChartInterval Parse(string s) =>
        TryParse(s, out var iv, out var err) ? iv : throw new FormatException(err);

    public static bool TryParse(string? text, out ChartInterval iv, out string error)
    {
        iv = default; error = "";
        var s = (text ?? "").Trim();
        if (s.Length < 2) { error = "Type a number and a unit, e.g. 90m, 2h, 2D, 1000V, 500T"; return false; }
        var unit = s[^1];
        if (unit == 'H') unit = 'h';
        else if (unit == 'd') unit = 'D';
        else if (unit == 'v') unit = 'V';
        else if (unit == 't') unit = 'T';
        if (unit is not ('m' or 'h' or 'D' or 'V' or 'T')) { error = "Unit must be m, h, D, V (volume) or T (ticks)"; return false; }
        var num = s[..^1].Trim();
        if (num.Length == 0 || num.Length > 6 || !num.All(char.IsAsciiDigit)) { error = "Use a whole number, e.g. 90m"; return false; }
        var n = int.Parse(num, System.Globalization.CultureInfo.InvariantCulture);
        if (n < 1) { error = "Interval must be at least 1"; return false; }
        if (unit is 'V' or 'T') { if (n > MaxTickUnits) { error = "Interval is too large"; return false; } }
        else if (unit == 'D' ? n > MaxDays : (long)n * (unit == 'h' ? 60 : 1) > MaxMinutes) { error = "Interval is too long"; return false; }
        if (unit == 'm' && n % 60 == 0) { n /= 60; unit = 'h'; }   // kanonicznie: 120m = 2h
        iv = new ChartInterval(n, unit);
        return true;
    }
}

public enum SessionMode { Eth, Rth }

public static class ChartIntervalExtensions
{
    public static IReadOnlyList<ChartInterval> All => ChartInterval.Presets;

    /// <summary>Parsuje etykietę z ustawień; przy błędzie zwraca <paramref name="fallback"/> (domyślnie 5m).</summary>
    public static ChartInterval Parse(string? s, ChartInterval? fallback = null) =>
        ChartInterval.TryParse(s, out var iv, out _) ? iv : fallback ?? ChartInterval.M5;
}
