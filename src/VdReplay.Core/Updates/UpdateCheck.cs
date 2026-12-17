using System.Text.Json;

namespace VdReplay.Core.Updates;

/// <summary>Sprawdzanie nowszej wersji: parsowanie tagu „v1.2.3”, porównanie wersji i odczyt odpowiedzi GitHub Releases (bez sieci).</summary>
public static class UpdateCheck
{
    public const string LatestReleaseUrl = "https://api.github.com/repos/Padrew0rglqhub/vd-replay/releases/latest";

    /// <summary>„v1.2.3”, „1.2.3”, „1.2.3-beta”, „1.2.3+abc” → Version; inaczej null. Brakujące człony = 0 (np. „v1.2” → 1.2.0).</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim();
        if (t[0] is 'v' or 'V') t = t[1..];
        var cut = t.IndexOfAny(['-', '+']);
        if (cut >= 0) t = t[..cut];
        var parts = t.Split('.');
        if (parts.Length is < 1 or > 3) return null;
        var n = new int[3];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n[i])) return null;
        return new Version(n[0], n[1], n[2]);
    }

    /// <summary>Czy tag wydania jest nowszy niż bieżąca wersja (nieczytelny tag lub wersja = nie).</summary>
    public static bool IsNewer(string? tag, string? current)
    {
        var a = ParseTag(tag); var b = ParseTag(current);
        return a is not null && b is not null && a > b;
    }

    /// <summary>Z JSON-a „releases/latest”: (tag, adres strony wydania) albo null, gdy to nie wydanie / zły JSON. Szkice i pre-release pomijane.</summary>
    public static (string Tag, string Url)? ParseRelease(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
            if (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
            if (!r.TryGetProperty("tag_name", out var t) || t.ValueKind != JsonValueKind.String) return null;
            var tag = t.GetString();
            if (ParseTag(tag) is null) return null;
            var url = r.TryGetProperty("html_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://github.com/", StringComparison.Ordinal)) return null;
            return (tag!, url);
        }
        catch (JsonException) { return null; }
    }
}
