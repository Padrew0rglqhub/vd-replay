using System.Text.Json;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Replay;

/// <summary>Sesja replaya: plik &lt;data&gt;/sessions/&lt;id&gt;/session.json. Kursor (CursorUs, µs epoch UTC) to bieżące miejsce odtwarzania.</summary>
public sealed class SessionInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Nazwa w UI: NQ / ES / MGC.</summary>
    public string Symbol { get; set; } = "MNQ";
    public long StartUs { get; set; }
    public long CursorUs { get; set; }
    public string Interval { get; set; } = "5m";
    public string Mode { get; set; } = "ETH";
    public DateTime CreatedUtc { get; set; }
    public DateTime ModifiedUtc { get; set; }

    /// <summary>Układ wykresów sesji (lista wykresów z symbolem/interwałem/ETH-RTH, układ, odpięte okna). Brak w starych plikach (jeden symbol) — wtedy powstaje z pól Symbol/Interval/Mode.</summary>
    public ChartLayoutState? Workspace { get; set; }

    /// <summary>Śledzenie aktywności (e7g): czas w backteście, zakresy rynku, ticki. Brak w starych plikach = null (dashboard pokazuje szacunek).</summary>
    public VdReplay.Core.Stats.SessionActivity? Activity { get; set; }

    /// <summary>Tagi sesji (wyszukiwarka dashboardu); brak w starych plikach = null.</summary>
    public List<string>? Tags { get; set; }

    /// <summary>Blind mode (okno Nowa sesja): daty ukryte do końca sesji. Brak w starych plikach = false.</summary>
    public bool Blind { get; set; }

    /// <summary>Blind mode zakończony (dojście do końca sesji albo „Reveal dates” na dashboardzie) — daty znów widać.</summary>
    public bool BlindRevealed { get; set; }

    /// <summary>Koniec sesji (µs epoch UTC; „End: Custom”); null = Automatic — sesja rośnie razem z replayem.</summary>
    public long? EndUs { get; set; }

    /// <summary>Daty tej sesji są teraz ukryte (blind mode przed końcem).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool DatesHidden => Blind && !BlindRevealed;

    /// <summary>Uzupełnia i naprawia układ (migracja starego pliku jednosymbolowego = układ „1” z jednym wykresem).</summary>
    public ChartLayoutState EnsureWorkspace()
    {
        Symbol = Instrument.Canonical(Symbol);
        Workspace ??= ChartLayoutState.Single(Symbol, Interval, Mode);
        Workspace.Normalize(Symbol, Interval, Mode);
        return Workspace;
    }

    /// <summary>Pola Symbol/Interval/Mode (lista sesji, zgodność wstecz) odzwierciedlają aktywny wykres.</summary>
    public void SyncLegacyFields()
    {
        if (Workspace is not { Charts.Count: > 0 } w) return;
        var c = w.Charts[Math.Clamp(w.Active, 0, w.Charts.Count - 1)];
        Symbol = c.Symbol; Interval = c.Interval; Mode = c.Mode;
    }

    /// <summary>Symbole wykresów sesji bez powtórzeń, w kolejności układu (np. "NQ+ES+MGC").</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string SymbolsLabel => Workspace is { Charts.Count: > 0 } w ? string.Join("+", w.Charts.Select(c => c.Symbol).Distinct()) : Symbol;

    [System.Text.Json.Serialization.JsonIgnore]
    public SessionMode SessionMode => string.Equals(Mode, "RTH", StringComparison.OrdinalIgnoreCase) ? SessionMode.Rth : SessionMode.Eth;
}

public sealed class SessionStore(string dataDir)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Root { get; } = Path.Combine(dataDir, "sessions");
    private string FilePath(string id) => Path.Combine(Root, id, "session.json");

    public static string DefaultName(string symbol, DateTime plStart) => $"{symbol} {plStart:yyyy-MM-dd}";

    /// <summary>Wszystkie poprawne sesje, najnowsze (wg daty utworzenia) u góry. Uszkodzone pliki są pomijane.</summary>
    public List<SessionInfo> List()
    {
        var res = new List<SessionInfo>();
        if (!Directory.Exists(Root)) return res;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var s = Load(Path.GetFileName(dir));
            if (s is not null) res.Add(s);
        }
        res.Sort((a, b) => b.CreatedUtc != a.CreatedUtc ? b.CreatedUtc.CompareTo(a.CreatedUtc) : string.CompareOrdinal(b.Id, a.Id));
        return res;
    }

    public SessionInfo? Load(string id)
    {
        try
        {
            var p = FilePath(id);
            if (!File.Exists(p)) return null;
            var s = JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(p));
            if (s is null || string.IsNullOrWhiteSpace(s.Id)) return null;
            s.EnsureWorkspace();
            s.Activity?.Normalize();
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public SessionInfo Create(string name, string symbol, long startUs, ChartInterval iv, SessionMode mode)
    {
        var m = mode == SessionMode.Rth ? "RTH" : "ETH";
        return Create(name, startUs, ChartLayoutState.Single(symbol, iv.Label, m));
    }

    /// <summary>Nowa sesja z gotowym układem wykresów (każdy wykres ma własny symbol/interwał).</summary>
    public SessionInfo Create(string name, long startUs, ChartLayoutState workspace)
    {
        var now = DateTime.UtcNow;
        var id = now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];
        var ws = workspace.Clone();
        ws.Normalize();
        var first = ws.Charts[Math.Clamp(ws.Active, 0, ws.Charts.Count - 1)];
        var s = new SessionInfo
        {
            Id = id, Name = string.IsNullOrWhiteSpace(name) ? first.Symbol : name.Trim(), Symbol = first.Symbol,
            StartUs = startUs, CursorUs = startUs, Interval = first.Interval, Mode = first.Mode,
            CreatedUtc = now, ModifiedUtc = now, Workspace = ws,
        };
        Write(s);
        return s;
    }

    /// <summary>Zapisuje sesję (aktualizuje datę zmiany). Kursor domyślnie nie cofa się względem zapisanego; <paramref name="allowCursorBack"/> — aktywna sesja po cofnięciu replaya.</summary>
    public void Save(SessionInfo s, bool allowCursorBack = false)
    {
        var prev = allowCursorBack ? null : Load(s.Id);
        if (prev is not null && s.CursorUs < prev.CursorUs) s.CursorUs = prev.CursorUs;
        s.ModifiedUtc = DateTime.UtcNow;
        s.SyncLegacyFields();
        Write(s);
    }

    public void Delete(string id)
    {
        var dir = Path.Combine(Root, id);
        if (id.Length > 0 && !id.Contains("..") && Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    private void Write(SessionInfo s)
    {
        Directory.CreateDirectory(Path.Combine(Root, s.Id));
        var p = FilePath(s.Id);
        var tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, p, overwrite: true);
    }
}
