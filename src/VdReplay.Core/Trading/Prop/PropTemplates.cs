using System.Text.Json;
using System.Text.Json.Serialization;

namespace VdReplay.Core.Trading.Prop;

public sealed class PropTemplateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Szablon zasad zapisany przez usera: JSON vd-replay-prop/1 w &lt;data&gt;/prop-templates/&lt;nazwa&gt;.json.</summary>
public sealed class PropTemplate
{
    public const string FormatId = "vd-replay-prop/1";
    public string Format { get; set; } = FormatId;
    public string Name { get; set; } = "";
    public PropRules Rules { get; set; } = new();

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Czyta szablon; zły plik = <see cref="PropTemplateException"/> z czytelnym powodem.</summary>
    public static PropTemplate Parse(string json)
    {
        PropTemplate? t;
        try { t = JsonSerializer.Deserialize<PropTemplate>(json, Json); }
        catch (JsonException ex) { throw new PropTemplateException("Not a valid prop template file: " + ex.Message, ex); }
        if (t is null || t.Format != FormatId) throw new PropTemplateException($"Not a prop template (expected format {FormatId}).");
        if (string.IsNullOrWhiteSpace(t.Name)) throw new PropTemplateException("The template has no name.");
        t.Rules ??= new();
        t.Name = t.Name.Trim();
        return t;
    }
}

/// <summary>Szablony zasad propa usera (zero wbudowanych): zapis, wczytanie, zmiana nazwy, usunięcie, import i eksport JSON.</summary>
public sealed class PropTemplates
{
    public const string Folder = "prop-templates";

    public PropTemplates(string dataDir) { Dir = Path.Combine(dataDir, Folder); Reload(); }

    public string Dir { get; }
    public List<PropTemplate> All { get; } = [];
    /// <summary>Pliki, których nie dało się wczytać (nazwa pliku: powód).</summary>
    public List<string> Errors { get; } = [];

    public void Reload()
    {
        All.Clear(); Errors.Clear();
        if (!Directory.Exists(Dir)) return;
        foreach (var f in Directory.GetFiles(Dir, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var t = PropTemplate.Parse(File.ReadAllText(f));
                if (Find(t.Name) is null) All.Add(t);
            }
            catch (Exception ex) when (ex is PropTemplateException or IOException or UnauthorizedAccessException) { Errors.Add(Path.GetFileName(f) + ": " + ex.Message); }
        }
    }

    public PropTemplate? Find(string? name) => name is null ? null : All.FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public string PathOf(string name) => Path.Combine(Dir, SafeFileName(name) + ".json");

    public static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string([.. name.Select(c => bad.Contains(c) ? '_' : c)]).Trim();
        return s.Length == 0 ? "template" : s;
    }

    /// <summary>Save as template: nowy albo nadpisanie szablonu o tej nazwie.</summary>
    public PropTemplate Save(string name, PropRules rules)
    {
        var n = name.Trim();
        if (n.Length == 0) throw new PropTemplateException("Enter a template name.");
        var t = Find(n) ?? new PropTemplate { Name = n };
        t.Rules = rules.Clone();
        Write(t);
        if (!All.Contains(t)) All.Add(t);
        return t;
    }

    public void Rename(PropTemplate t, string name)
    {
        var n = name.Trim();
        if (n.Length == 0 || string.Equals(n, t.Name, StringComparison.Ordinal)) return;
        if (Find(n) is { } other && other != t) throw new PropTemplateException($"A template named \"{n}\" already exists.");
        var old = PathOf(t.Name);
        t.Name = n;
        Write(t);
        if (!string.Equals(old, PathOf(n), StringComparison.OrdinalIgnoreCase) && File.Exists(old)) File.Delete(old);
    }

    public void Delete(PropTemplate t)
    {
        var p = PathOf(t.Name);
        if (File.Exists(p)) File.Delete(p);
        All.Remove(t);
    }

    /// <summary>Import pliku .json (zły plik = <see cref="PropTemplateException"/>); kolizja nazwy = numer.</summary>
    public PropTemplate Import(string path)
    {
        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new PropTemplateException("Cannot read the file: " + ex.Message, ex); }
        var t = PropTemplate.Parse(json);
        t.Name = FreeName(t.Name);
        Write(t);
        All.Add(t);
        return t;
    }

    public static void Export(PropTemplate t, string path) => File.WriteAllText(path, t.ToJson());

    public string FreeName(string wanted)
    {
        var n = wanted.Trim();
        if (n.Length == 0) n = "My challenge";
        if (Find(n) is null) return n;
        for (var i = 2; ; i++) if (Find($"{n} {i}") is null) return $"{n} {i}";
    }

    private void Write(PropTemplate t)
    {
        Directory.CreateDirectory(Dir);
        var path = PathOf(t.Name);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, t.ToJson());
        File.Move(tmp, path, overwrite: true);
    }
}
