using System.Text.Json;

namespace VdReplay.Core.Settings;

/// <summary>Zapis/odczyt settings.json. Brak lub uszkodzony plik daje ustawienia domyślne (nigdy wyjątek).</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public SettingsStore(string dataDir) => DataDir = dataDir;

    public string DataDir { get; }
    public string FilePath => Path.Combine(DataDir, "settings.json");

    /// <summary>Folder danych: argument --data albo %APPDATA%/VdReplay.</summary>
    public static string ResolveDataDir(string? overrideDir) =>
        !string.IsNullOrWhiteSpace(overrideDir)
            ? Path.GetFullPath(overrideDir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VdReplay");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
            s?.History?.Normalize();
            s?.Chart?.Normalize();
            if (s is not null) { s.Ai ??= new(); s.Normalize(); }
            return s ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DataDir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
