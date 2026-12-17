using System.IO;
using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App;

/// <summary>
/// Presety Big trades wspólne dla całej apki (power-presets.json w folderze danych, jak indicator-defaults.json). Pierwsze uruchomienie bez pliku:
/// bieżąca konfiguracja wykresów staje się presetem domyślnym. Włączone tylko w prawdziwej apce (<see cref="Enabled"/>) — zrzuty i testy go nie ruszają.
/// </summary>
internal static class PowerPresetStore
{
    public static bool Enabled { get; set; }
    private static PowerPresetBook? _book;
    private static string? FilePath => string.IsNullOrEmpty(DataHub.DataDir) ? null : Path.Combine(DataHub.DataDir, "power-presets.json");

    public static PowerPresetBook Book => _book ??= Load() ?? PowerPresetBook.Migrate([]);

    /// <summary>Wczytuje plik albo (pierwszy raz) buduje presety z ustawień podanych wykresów; wołane przy ułożeniu wykresów.</summary>
    public static void EnsureLoaded(IEnumerable<ChartViewModel> charts)
    {
        if (!Enabled || _book is not null) return;
        _book = Load();
        if (_book is not null) return;
        _book = PowerPresetBook.Migrate(charts.Select(c => (c.Instrument.UiName, c.Mode, c.Va)));
        Save();
    }

    public static void Save()
    {
        try { if (FilePath is { } p && _book is { } b) File.WriteAllText(p, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static PowerPresetBook? Load()
    {
        try
        {
            if (FilePath is not { } p || !File.Exists(p)) return null;
            var b = JsonSerializer.Deserialize<PowerPresetBook>(File.ReadAllText(p));
            b?.Normalize();
            return b;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
