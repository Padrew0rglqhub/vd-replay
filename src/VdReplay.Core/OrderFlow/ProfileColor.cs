using System.Globalization;

namespace VdReplay.Core.OrderFlow;

/// <summary>Kolor wybrany przez użytkownika dla profilu (zapis w ustawieniach jako tekst HEX): parsowanie i normalizacja zapisu.</summary>
public static class ProfileColor
{
    /// <summary>Domyślne krycie wypełnienia Value Area (w procentach) — tyle, ile było przed dodaniem wyboru koloru.</summary>
    public const int DefaultOpacity = 38;
    /// <summary>Słupki poza Value Area mają tę część krycia słupków Value Area (przed zmianą 13 % przy 38 %).</summary>
    public const double OutsideVaRatio = 0.34;

    /// <summary>Przyjmuje 6 lub 3 cyfry szesnastkowe, z „#” lub bez, w dowolnej wielkości liter; inaczej false.</summary>
    public static bool TryParse(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        var s = (text ?? "").Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return false;
        r = byte.Parse(s.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        g = byte.Parse(s.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        b = byte.Parse(s.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return true;
    }

    public static string Format(byte r, byte g, byte b) => "#" + r.ToString("X2", CultureInfo.InvariantCulture) + g.ToString("X2", CultureInfo.InvariantCulture) + b.ToString("X2", CultureInfo.InvariantCulture);

    /// <summary>Zapis w jednej postaci (6 cyfr, wielkie litery, z „#”); null dla pustego lub błędnego — czyli „kolor domyślny”.</summary>
    public static string? Normalize(string? text) => TryParse(text, out var r, out var g, out var b) ? Format(r, g, b) : null;

    public static int ClampOpacity(int percent) => Math.Clamp(percent, 5, 100);
}

/// <summary>Wygląd profilu zapisywany w ustawieniach: kolor histogramu (null = domyślny z palety) i krycie. Wspólne dla Left/Right i Step profile.</summary>
public abstract class ProfileLook
{
    /// <summary>Kolor histogramu jako HEX; null = kolor domyślny z palety (stare zapisy bez tego pola).</summary>
    public string? Color { get; set; }
    /// <summary>Krycie wypełnienia Value Area w procentach; reszta profilu jest słabsza (<see cref="ProfileColor.OutsideVaRatio"/>).</summary>
    public int Opacity { get; set; } = ProfileColor.DefaultOpacity;

    protected void NormalizeLook() { Color = ProfileColor.Normalize(Color); Opacity = ProfileColor.ClampOpacity(Opacity); }
}
