using System.Text.Json.Serialization;

namespace VdReplay.Core.Trading;

/// <summary>Zrzut ekranu sesji: plik względem katalogu sesji, rodzaj (entry / exit / manual), TRADE i fill / wiersz, którego dotyczy.</summary>
public sealed class ShotRecord
{
    public const string Entry = "entry", ExitKind = "exit", Manual = "manual";
    /// <summary>Ścieżka względna od katalogu sesji, z „/”: shots/t3-f2-entry.png.</summary>
    public string File { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>TRADE (tN); null = zrzut ręczny sesji bez otwartej pozycji.</summary>
    public string? TradeId { get; set; }
    /// <summary>Fill wejścia (fN), wiersz zamknięcia (cN) albo numer zrzutu ręcznego (mN).</summary>
    public string RefId { get; set; } = "";
    /// <summary>0 = główne okno, 1.. = odpięte okna.</summary>
    public int Window { get; set; }
    /// <summary>Chwila replaya (µs UTC).</summary>
    public long Us { get; set; }
}

/// <summary>
/// Zrzuty i notatki sesji SIM (zapisywane w sim.json, eksportowane w trades.json /2). Notatka należy do TRADE (tradeId) — wszystkie wiersze
/// częściowych zamknięć widzą tę samą. Cofnięcie replaya: <see cref="Prune"/> usuwa zrzuty i notatki trade'ów, których już nie ma.
/// </summary>
public sealed class TradeNotebook
{
    public const string ShotsDir = "shots";
    public List<ShotRecord> Shots { get; set; } = [];
    public Dictionary<string, string> Notes { get; set; } = [];
    public string SessionNote { get; set; } = "";
    public int NextManual { get; set; } = 1;
    /// <summary>Podsumowania AI journal per TRADE (e6f); brak w starych plikach = pusty.</summary>
    public Dictionary<string, string> AiSummaries { get; set; } = [];

    /// <summary>Zmienia się przy każdej zmianie zrzutów i notatek (odświeżanie widoków).</summary>
    [JsonIgnore] public int Version { get; private set; }
    public void Touch() => Version++;

    /// <summary>Nazwa pliku: &lt;trade|session&gt;-&lt;ref&gt;-&lt;rodzaj&gt;[-wN].png (wN = odpięte okno, główne = w1).</summary>
    public static string ShotName(string? tradeId, string refId, string kind, int window) =>
        $"{(string.IsNullOrEmpty(tradeId) ? "session" : tradeId)}-{refId}-{kind}{(window > 0 ? "-w" + (window + 1) : "")}.png";

    /// <summary>Dopisuje zrzut (ten sam plik = zastępuje wpis).</summary>
    public ShotRecord AddShot(string? tradeId, string refId, string kind, int window, long us)
    {
        var rec = new ShotRecord { File = ShotsDir + "/" + ShotName(tradeId, refId, kind, window), Kind = kind, TradeId = string.IsNullOrEmpty(tradeId) ? null : tradeId, RefId = refId, Window = window, Us = us };
        Shots.RemoveAll(s => s.File == rec.File);
        Shots.Add(rec);
        Touch();
        return rec;
    }

    /// <summary>Kolejny numer zrzutu ręcznego (m1, m2…).</summary>
    public string NextManualRef() => "m" + NextManual++;

    public IReadOnlyList<ShotRecord> ShotsOf(string tradeId) =>
        Shots.Where(s => s.TradeId == tradeId).OrderBy(s => s.Us).ThenBy(s => KindOrder(s.Kind)).ThenBy(s => s.Window).ToList();
    public IReadOnlyList<ShotRecord> SessionShots() => Shots.Where(s => s.TradeId is null).OrderBy(s => s.Us).ThenBy(s => s.Window).ToList();
    private static int KindOrder(string k) => k == ShotRecord.Entry ? 0 : k == ShotRecord.Manual ? 1 : 2;

    public string NoteOf(string tradeId) => Notes.TryGetValue(tradeId, out var n) ? n : "";
    public bool HasNote(string tradeId) => Notes.TryGetValue(tradeId, out var n) && !string.IsNullOrWhiteSpace(n);

    /// <summary>Notatka TRADE (pusta = usunięta). True = coś się zmieniło.</summary>
    public bool SetNote(string tradeId, string text)
    {
        if (NoteOf(tradeId) == text) return false;
        if (string.IsNullOrEmpty(text)) Notes.Remove(tradeId); else Notes[tradeId] = text;
        Touch();
        return true;
    }

    public string? AiSummaryOf(string tradeId) => AiSummaries is not null && AiSummaries.TryGetValue(tradeId, out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    /// <summary>Podsumowanie AI journal TRADE (puste = usunięte). True = zmiana.</summary>
    public bool SetAiSummary(string tradeId, string? text)
    {
        AiSummaries ??= [];
        text = text?.Trim() ?? "";
        if ((AiSummaryOf(tradeId) ?? "") == text) return false;
        if (text.Length == 0) AiSummaries.Remove(tradeId); else AiSummaries[tradeId] = text;
        Touch();
        return true;
    }

    public bool SetSessionNote(string text)
    {
        if (SessionNote == (text ?? "")) return false;
        SessionNote = text ?? "";
        Touch();
        return true;
    }

    /// <summary>Czy zrzut wskazuje na istniejący trade i fill / wiersz (ręczne sesji zawsze).</summary>
    public static bool IsAlive(ShotRecord s, SimBroker b) => IsAlive(s.TradeId, s.RefId, s.Kind, Ids(b));

    private static bool IsAlive(string? tradeId, string refId, string kind, (HashSet<string> Trades, HashSet<string> Refs) ids) =>
        tradeId is null || (ids.Trades.Contains(tradeId) && (kind == ShotRecord.Manual || ids.Refs.Contains(refId)));

    private static (HashSet<string> Trades, HashSet<string> Refs) Ids(SimBroker b)
    {
        var trades = new HashSet<string>(b.Trades.Select(t => t.Id));
        trades.UnionWith(b.History.Select(h => h.TradeId));
        var refs = new HashSet<string>(b.Fills.Select(f => f.Id));
        refs.UnionWith(b.History.Select(h => h.Id));
        return (trades, refs);
    }

    /// <summary>Czy trade jeszcze istnieje (otwarty albo w historii).</summary>
    public static bool TradeExists(SimBroker b, string tradeId) => b.Trades.Any(t => t.Id == tradeId) || b.History.Any(h => h.TradeId == tradeId);

    /// <summary>
    /// Po cofnięciu: usuwa zrzuty, notatki i podsumowania AI trade'ów / filli, których broker już nie ma, a z dysku ich pliki, wszystkie pliki
    /// w shots/ bez wpisu (sieroty) i rozmowy AI journal (ai/&lt;tradeId&gt;.json) znikniętych trade'ów. Zwraca ścieżki względne usuniętych wpisów.
    /// </summary>
    public IReadOnlyList<string> Prune(SimBroker b, string? sessionDir)
    {
        var ids = Ids(b);
        var dead = Shots.Where(s => !IsAlive(s.TradeId, s.RefId, s.Kind, ids)).ToList();
        foreach (var s in dead) Shots.Remove(s);
        var deadNotes = Notes.Keys.Where(k => !ids.Trades.Contains(k)).ToList();
        foreach (var k in deadNotes) Notes.Remove(k);
        AiSummaries ??= [];
        var deadAi = AiSummaries.Keys.Where(k => !ids.Trades.Contains(k)).ToList();
        foreach (var k in deadAi) AiSummaries.Remove(k);
        if (dead.Count > 0 || deadNotes.Count > 0 || deadAi.Count > 0) Touch();
        if (sessionDir is not null) { Sweep(sessionDir); VdReplay.Core.Ai.AiChatStore.Prune(sessionDir, ids.Trades); }
        return dead.Select(s => s.File).ToList();
    }

    /// <summary>Usuwa z &lt;sesja&gt;/shots pliki, na które nie wskazuje żaden wpis.</summary>
    public void Sweep(string sessionDir)
    {
        var dir = Path.Combine(sessionDir, ShotsDir);
        if (!Directory.Exists(dir)) return;
        var keep = new HashSet<string>(Shots.Select(s => Path.GetFileName(s.File)), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            if (keep.Contains(Path.GetFileName(f)) || f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Pełna ścieżka pliku zrzutu.</summary>
    public static string FullPath(string sessionDir, ShotRecord s) => Path.Combine(sessionDir, s.File.Replace('/', Path.DirectorySeparatorChar));
}
