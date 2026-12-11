using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace VdReplay.Core.Custom;

/// <summary>Plik wskaźnika w &lt;data&gt;/indicators: nazwa (= nazwa pliku bez .cs), źródło, wynik kompilacji, czy od AI, wersja (rośnie przy każdej zmianie).</summary>
public sealed class CustomEntry(string name, string path, string source, CompileResult result, int version)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public string Source { get; } = source;
    public CompileResult Result { get; } = result;
    public int Version { get; } = version;
    /// <summary>Utworzony przez AI (MCP) — w legendzie znaczek „AI”. Znacznik w pierwszej linii pliku: <see cref="CustomCatalog.AiMarker"/>.</summary>
    public bool Ai => Source.TrimStart().StartsWith(CustomCatalog.AiMarker, StringComparison.Ordinal);
    public bool Ok => Result.Ok;
    /// <summary>Nazwa z kodu (Name w konstruktorze), a gdy brak — nazwa pliku.</summary>
    public string DisplayName => Result.Info is { Name: { Length: > 0 } n } ? n : Name;
}

/// <summary>
/// Katalog własnych wskaźników: pliki *.cs w &lt;data&gt;/indicators, kompilacja przy starcie i przy każdej zmianie pliku na dysku
/// (FileSystemWatcher, hot reload), zapis/import/usuwanie. Skompilowane .dll w podkatalogu .cache (per skrót źródła).
/// </summary>
public sealed class CustomCatalog : IDisposable
{
    public const string AiMarker = "// @vdr-origin: ai";
    public const string IdPrefix = "custom:";

    /// <summary>Katalog aplikacji (rejestr wskaźników i MCP sięgają tu po własne wskaźniki); null = brak (np. testy bez katalogu).</summary>
    public static CustomCatalog? Current { get; set; }

    private readonly ConcurrentDictionary<string, CustomEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileSystemWatcher? _watch;
    private readonly ConcurrentDictionary<string, Timer> _pending = new(StringComparer.OrdinalIgnoreCase);
    private int _version;

    public string Folder { get; }
    public string CacheDir => System.IO.Path.Combine(Folder, ".cache");
    /// <summary>Zmiana wskaźnika (nazwa): kompilacja po zapisie/edycji na dysku, nowy, usunięty. Wołane z wątku puli.</summary>
    public event Action<string>? Changed;

    public CustomCatalog(string folder, bool watch = true)
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
        foreach (var f in Directory.EnumerateFiles(folder, "*.cs")) Load(System.IO.Path.GetFileNameWithoutExtension(f), raise: false);
        if (!watch) return;
        _watch = new FileSystemWatcher(folder, "*.cs") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, IncludeSubdirectories = false };
        _watch.Changed += (_, e) => Later(e.Name);
        _watch.Created += (_, e) => Later(e.Name);
        _watch.Deleted += (_, e) => Later(e.Name);
        _watch.Renamed += (_, e) => { Later(e.OldName); Later(e.Name); };
        _watch.EnableRaisingEvents = true;
    }

    public static string Id(string name) => IdPrefix + name;
    public static string? NameOf(string id) => id.StartsWith(IdPrefix, StringComparison.Ordinal) ? id[IdPrefix.Length..] : null;

    /// <summary>Dozwolona nazwa wskaźnika (= nazwa pliku): litery, cyfry, _ -, spacja; 1–60 znaków.</summary>
    public static bool ValidName(string? name) => name is { Length: >= 1 and <= 60 } && Regex.IsMatch(name, @"^[A-Za-z0-9_][A-Za-z0-9_\- ]*$") && name.Trim() == name;

    public IReadOnlyList<CustomEntry> Entries => [.. _entries.Values.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
    public CustomEntry? Find(string name) => _entries.TryGetValue(name, out var e) ? e : null;
    public string PathOf(string name) => System.IO.Path.Combine(Folder, name + ".cs");

    /// <summary>(Prze)kompiluje plik z dysku; null = pliku nie ma (wpis usunięty).</summary>
    public CustomEntry? Load(string name, bool raise = true)
    {
        var path = PathOf(name);
        string src;
        try
        {
            if (!File.Exists(path)) { if (_entries.TryRemove(name, out _) && raise) Changed?.Invoke(name); return null; }
            src = File.ReadAllText(path);
        }
        catch (IOException) { return Find(name); }
        catch (UnauthorizedAccessException) { return Find(name); }
        if (Find(name) is { } old && old.Source == src) return old;   // ten sam kod (np. echo własnego zapisu z watchera) — bez zdarzenia
        var res = IndicatorCompiler.Compile(src, CacheDir);
        var e = new CustomEntry(name, path, src, res, Interlocked.Increment(ref _version));
        _entries[name] = e;
        if (raise) Changed?.Invoke(name);
        return e;
    }

    /// <summary>Zapisuje kod do &lt;nazwa&gt;.cs i kompiluje (błędy w wyniku). ai = dopisz znacznik „od AI” w pierwszej linii (jeśli go nie ma).</summary>
    public CustomEntry Save(string name, string code, bool ai = false)
    {
        if (!ValidName(name)) throw new ArgumentException("Name: letters, digits, space, _ and - (max 60).", nameof(name));
        code = code.Replace("\r\n", "\n");
        if (ai && !code.TrimStart().StartsWith(AiMarker, StringComparison.Ordinal)) code = AiMarker + "\n" + code;
        File.WriteAllText(PathOf(name), code.Replace("\n", Environment.NewLine));
        return Load(name) ?? throw new IOException("Could not read back " + PathOf(name));
    }

    /// <summary>Kopiuje plik .cs do katalogu (nazwa wolna: „Nazwa”, „Nazwa 2”…) i kompiluje.</summary>
    public CustomEntry Import(string file)
    {
        var baseName = Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(file), @"[^A-Za-z0-9_\- ]", "_").Trim();
        if (baseName.Length == 0 || !char.IsLetterOrDigit(baseName[0]) && baseName[0] != '_') baseName = "Indicator" + (baseName.Length > 0 ? "_" + baseName : "");
        if (baseName.Length > 50) baseName = baseName[..50].Trim();
        var name = baseName;
        for (var i = 2; File.Exists(PathOf(name)); i++) name = baseName + " " + i;
        var code = File.ReadAllText(file);
        if (code.TrimStart().StartsWith(AiMarker, StringComparison.Ordinal)) code = code.TrimStart()[AiMarker.Length..].TrimStart('\r', '\n');   // import = kod od człowieka
        return Save(name, code);
    }

    public bool Delete(string name)
    {
        var p = PathOf(name);
        if (!File.Exists(p)) return false;
        File.Delete(p);
        Load(name);
        return true;
    }

    /// <summary>Nowa wolna nazwa „baseName”, „baseName 2”…</summary>
    public string FreeName(string baseName)
    {
        var n = baseName;
        for (var i = 2; File.Exists(PathOf(n)); i++) n = baseName + " " + i;
        return n;
    }

    // zdarzenia watchera przychodzą seriami (zapis = kilka Changed) — kompilacja 250 ms po ostatnim
    private void Later(string? fileName)
    {
        if (fileName is null || !fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return;
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var t = _pending.GetOrAdd(name, n => new Timer(_ => { _pending.TryRemove(n, out var x); x?.Dispose(); try { Load(n); } catch (Exception) { /* zostaje poprzedni stan */ } }));
        t.Change(250, Timeout.Infinite);
    }

    public void Dispose()
    {
        _watch?.Dispose();
        foreach (var t in _pending.Values) t.Dispose();
        _pending.Clear();
        if (Current == this) Current = null;
    }
}
