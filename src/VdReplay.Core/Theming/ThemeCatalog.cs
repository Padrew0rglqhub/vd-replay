namespace VdReplay.Core.Theming;

/// <summary>
/// Motywy: wbudowane (tylko do odczytu, zasoby <c>Themes/*.json</c>) + własne użytkownika w <c>&lt;data&gt;/themes/&lt;nazwa&gt;.json</c>.
/// Aktywny motyw jest zapisany globalnie w settings.json (nazwa); null albo nieznana nazwa = VD Dark.
/// </summary>
public sealed class ThemeCatalog
{
    public const string DefaultName = "VD Dark";
    private static readonly string[] BuiltInFiles = ["vd-dark.json", "light.json", "high-contrast.json"];

    public static IReadOnlyList<ThemeFile> BuiltIns { get; } = LoadBuiltIns();

    /// <summary>Kolory VD Dark (= Palette.xaml) — wartości domyślne każdego motywu.</summary>
    public static IReadOnlyDictionary<string, uint> Defaults { get; } = BuiltIns[0].Colors.ToDictionary(kv => kv.Key, kv => ThemeFile.TryParseColor(kv.Value, out var c) ? c : 0u);

    /// <summary>Komplet kolorów motywu: brakujące klucze z motywu bazowego (wbudowanego, z którego powstał; domyślnie VD Dark).</summary>
    public static Dictionary<string, uint> ColorsOf(ThemeFile t) => t.Resolve(BaseOf(t));

    private static List<ThemeFile> LoadBuiltIns()
    {
        var asm = typeof(ThemeCatalog).Assembly;
        var list = new List<ThemeFile>();
        foreach (var f in BuiltInFiles)
        {
            using var s = asm.GetManifestResourceStream("Themes/" + f) ?? throw new InvalidOperationException("Missing built-in theme " + f);
            using var r = new StreamReader(s);
            var t = ThemeFile.Parse(r.ReadToEnd());
            t.BuiltIn = true;
            list.Add(t);
        }
        return list;
    }

    public ThemeCatalog(string dataDir) { Dir = Path.Combine(dataDir, "themes"); Reload(); }

    public string Dir { get; }
    public List<ThemeFile> User { get; } = [];
    /// <summary>Pliki w folderze motywów, których nie dało się wczytać (nazwa pliku → opis błędu).</summary>
    public List<string> Errors { get; } = [];

    public IEnumerable<ThemeFile> All => BuiltIns.Concat(User);

    public void Reload()
    {
        User.Clear(); Errors.Clear();
        if (!Directory.Exists(Dir)) return;
        foreach (var f in Directory.GetFiles(Dir, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var t = ThemeFile.Parse(File.ReadAllText(f));
                if (Find(t.Name) is null) User.Add(t);
            }
            catch (Exception ex) when (ex is ThemeFormatException or IOException or UnauthorizedAccessException) { Errors.Add(Path.GetFileName(f) + ": " + ex.Message); }
        }
    }

    public ThemeFile? Find(string? name) => name is null ? null : All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Motyw do użycia: o tej nazwie, a gdy go brak — VD Dark.</summary>
    public ThemeFile Get(string? name) => Find(name) ?? BuiltIns[0];

    /// <summary>Kolory wbudowanego motywu, z którego powstał <paramref name="t"/> (cel „Reset to default”).</summary>
    public static IReadOnlyDictionary<string, uint> BaseOf(ThemeFile t)
    {
        var b = BuiltIns.FirstOrDefault(x => string.Equals(x.Name, t.BuiltIn ? t.Name : t.BasedOn, StringComparison.OrdinalIgnoreCase)) ?? BuiltIns[0];
        return b.Resolve(Defaults);
    }

    /// <summary>Nazwa, której jeszcze nie ma („Light copy”, „Light copy 2”…).</summary>
    public string FreeName(string wanted)
    {
        var n = wanted.Trim();
        if (n.Length == 0) n = "My theme";
        if (Find(n) is null) return n;
        for (var i = 2; ; i++) if (Find($"{n} {i}") is null) return $"{n} {i}";
    }

    public string PathOf(ThemeFile t) => Path.Combine(Dir, SafeFileName(t.Name) + ".json");

    public static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string([.. name.Select(c => bad.Contains(c) ? '_' : c)]).Trim();
        return s.Length == 0 ? "theme" : s;
    }

    /// <summary>Zapis własnego motywu (wbudowanych nie wolno nadpisać).</summary>
    public void Save(ThemeFile t)
    {
        if (t.BuiltIn) throw new InvalidOperationException("Built-in themes are read-only.");
        Directory.CreateDirectory(Dir);
        var path = PathOf(t);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, t.ToJson());
        File.Move(tmp, path, overwrite: true);
        if (!User.Contains(t)) User.Add(t);
    }

    /// <summary>Duplikat (motyw własny, zapisany od razu).</summary>
    public ThemeFile Duplicate(ThemeFile src, string? name = null)
    {
        var t = src.Copy(FreeName(name ?? src.Name + " copy"));
        Save(t);
        return t;
    }

    public void Delete(ThemeFile t)
    {
        if (t.BuiltIn) throw new InvalidOperationException("Built-in themes cannot be deleted.");
        var p = PathOf(t);
        if (File.Exists(p)) File.Delete(p);
        User.Remove(t);
    }

    public void Rename(ThemeFile t, string name)
    {
        if (t.BuiltIn) throw new InvalidOperationException("Built-in themes cannot be renamed.");
        var n = name.Trim();
        if (n.Length == 0 || string.Equals(n, t.Name, StringComparison.Ordinal)) return;
        if (Find(n) is { } other && other != t) throw new ThemeFormatException($"A theme named \"{n}\" already exists.");
        var old = PathOf(t);
        t.Name = n;
        Save(t);
        if (!string.Equals(old, PathOf(t), StringComparison.OrdinalIgnoreCase) && File.Exists(old)) File.Delete(old);
    }

    /// <summary>Import pliku .json: sprawdza go (zły plik = <see cref="ThemeFormatException"/>), przy kolizji nazwy dodaje numer.</summary>
    public ThemeFile Import(string path)
    {
        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ThemeFormatException("Cannot read the file: " + ex.Message, ex); }
        var t = ThemeFile.Parse(json);
        t.Name = FreeName(t.Name);
        Save(t);
        return t;
    }

    /// <summary>Eksport (także motywu wbudowanego): komplet kluczy, żeby plik działał niezależnie od wersji domyślnej.</summary>
    public static void Export(ThemeFile t, string path)
    {
        var full = ColorsOf(t);
        var e = new ThemeFile { Name = t.Name, Description = t.Description, BasedOn = t.BuiltIn ? t.Name : t.BasedOn,
            Colors = full.ToDictionary(kv => kv.Key, kv => ThemeFile.FormatColor(kv.Value)) };
        File.WriteAllText(path, e.ToJson());
    }
}
