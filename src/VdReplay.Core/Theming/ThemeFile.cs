using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VdReplay.Core.Theming;

/// <summary>Błąd pliku motywu z czytelnym opisem (pokazywany użytkownikowi przy imporcie).</summary>
public sealed class ThemeFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Motyw kolorów (<c>vd-replay-theme/1</c>): klucz palety (np. <c>BackColor</c>) → kolor <c>#AARRGGBB</c>.
/// Brakujący klucz = wartość domyślna (VD Dark), nieznany klucz jest pomijany.
/// </summary>
public sealed class ThemeFile
{
    public const string FormatId = "vd-replay-theme/1";

    [JsonPropertyName("format")] public string Format { get; set; } = FormatId;
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string? Description { get; set; }
    /// <summary>Wbudowany motyw, z którego powstał (cel „Reset to default”); null = VD Dark.</summary>
    [JsonPropertyName("basedOn")] public string? BasedOn { get; set; }
    [JsonPropertyName("colors")] public Dictionary<string, string> Colors { get; set; } = [];

    [JsonIgnore] public bool BuiltIn { get; internal set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Wczytuje i sprawdza motyw; zły plik = <see cref="ThemeFormatException"/> z opisem, co jest nie tak.</summary>
    public static ThemeFile Parse(string json)
    {
        ThemeFile? t;
        try { t = JsonSerializer.Deserialize<ThemeFile>(json, new JsonSerializerOptions { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new ThemeFormatException($"This is not a valid theme file: JSON error at line {(ex.LineNumber ?? 0) + 1}.", ex); }
        if (t is null) throw new ThemeFormatException("This is not a valid theme file: it is empty.");
        if (t.Format != FormatId) throw new ThemeFormatException($"Unknown theme format \"{t.Format}\" (expected \"{FormatId}\").");
        t.Name = (t.Name ?? "").Trim();
        if (t.Name.Length == 0) throw new ThemeFormatException("The theme has no name.");
        t.Colors ??= [];
        foreach (var (k, v) in t.Colors)
            if (!TryParseColor(v, out _)) throw new ThemeFormatException($"Color \"{k}\" has a wrong value \"{v}\" (expected #AARRGGBB or #RRGGBB).");
        return t;
    }

    /// <summary>Kolor <c>#AARRGGBB</c> albo <c>#RRGGBB</c> (krycie 100 %) → ARGB.</summary>
    public static bool TryParseColor(string? text, out uint argb)
    {
        argb = 0;
        var s = text?.Trim() ?? "";
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length is not (6 or 8) || !uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return false;
        argb = s.Length == 6 ? 0xFF000000u | v : v;
        return true;
    }

    public static string FormatColor(uint argb) => "#" + argb.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>Pełny zestaw kolorów: wartości domyślne nadpisane kolorami motywu (tylko znane klucze).</summary>
    public Dictionary<string, uint> Resolve(IReadOnlyDictionary<string, uint> defaults)
    {
        var r = new Dictionary<string, uint>(defaults);
        foreach (var (k, v) in Colors)
            if (r.ContainsKey(k) && TryParseColor(v, out var c)) r[k] = c;
        return r;
    }

    public ThemeFile Copy(string name) => new()
    {
        Name = name, Description = Description, BasedOn = BasedOn ?? (BuiltIn ? Name : null),
        Colors = new Dictionary<string, string>(Colors),
    };
}

/// <summary>Kontrast tekstu wg WCAG 2 (luminancja względna, 1..21).</summary>
public static class ThemeContrast
{
    private static double Lin(uint c) { var s = c / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }

    public static double Luminance(uint argb) =>
        0.2126 * Lin((argb >> 16) & 0xFF) + 0.7152 * Lin((argb >> 8) & 0xFF) + 0.0722 * Lin(argb & 0xFF);

    public static double Ratio(uint a, uint b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
