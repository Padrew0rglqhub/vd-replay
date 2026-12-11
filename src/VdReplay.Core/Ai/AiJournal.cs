using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Ai;

/// <summary>Wypowiedź w zapisanej rozmowie AI journal. <see cref="Hidden"/> = wiadomość techniczna (dane trade'u, start onboardingu) — nie pokazywana jako dymek.</summary>
public sealed class AiTurn
{
    public string Role { get; set; } = "user";
    public string Text { get; set; } = "";
    public string Utc { get; set; } = "";
    public bool Hidden { get; set; }
    /// <summary>Zrzuty dołączone do tej wiadomości (ścieżki względne od katalogu sesji).</summary>
    public List<string> Shots { get; set; } = [];
    [JsonIgnore] public bool IsUser => Role == "user";
}

/// <summary>Rozmowa AI journal: per trade (<c>sessions/&lt;id&gt;/ai/&lt;tradeId&gt;.json</c>) albo onboarding (<c>&lt;data&gt;/ai/onboarding.json</c>).</summary>
public sealed class AiChat
{
    public string Format { get; set; } = "vd-replay-ai-chat/1";
    public string TradeId { get; set; } = "";
    public List<AiTurn> Turns { get; set; } = [];

    public AiTurn Add(string role, string text, bool hidden = false, IEnumerable<string>? shots = null)
    {
        var t = new AiTurn { Role = role, Text = text, Hidden = hidden, Utc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), Shots = shots?.ToList() ?? [] };
        Turns.Add(t);
        return t;
    }

    public string? LastAssistant => Turns.LastOrDefault(t => !t.IsUser && t.Text.Trim().Length > 0)?.Text;
}

/// <summary>Zapis rozmów AI journal na dysku (atomowo); cofnięcie replaya usuwa rozmowy trade'ów, których już nie ma.</summary>
public static class AiChatStore
{
    public const string Dir = "ai";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    public static string PathOf(string sessionDir, string tradeId) => Path.Combine(sessionDir, Dir, Safe(tradeId) + ".json");

    public static AiChat? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var c = JsonSerializer.Deserialize<AiChat>(File.ReadAllText(path), Json);
            if (c is not null) { c.Turns ??= []; foreach (var t in c.Turns) { t.Shots ??= []; t.Text ??= ""; } }
            return c;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public static void Save(string path, AiChat chat)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(chat, Json));
        File.Move(tmp, path, overwrite: true);
    }

    public static void Delete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    /// <summary>Usuwa z &lt;sesja&gt;/ai rozmowy trade'ów spoza <paramref name="alive"/>. Zwraca nazwy usuniętych plików.</summary>
    public static IReadOnlyList<string> Prune(string sessionDir, ISet<string> alive)
    {
        var dir = Path.Combine(sessionDir, Dir);
        var gone = new List<string>();
        if (!Directory.Exists(dir)) return gone;
        var keep = new HashSet<string>(alive.Select(Safe), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
        {
            if (keep.Contains(Path.GetFileNameWithoutExtension(f))) continue;
            try { File.Delete(f); gone.Add(Path.GetFileName(f)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return gone;
    }

    private static string Safe(string id) => string.Concat((id ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}

/// <summary>
/// Prompty AI journal: domyślny prompt (plik &lt;data&gt;/ai/journal_prompt.md, edytowalny), onboarding, profil współpracy (&lt;data&gt;/ai/profile.md),
/// opis trade'u dla AI i wyciąganie podsumowania / profilu z odpowiedzi.
/// </summary>
public static class JournalPrompts
{
    public const string PromptFile = "journal_prompt.md", ProfileFile = "profile.md", OnboardingFile = "onboarding.json";
    public const string SummaryMarker = "SUMMARY:", ProfileMarker = "PROFILE:";

    public const string DefaultJournalPrompt =
"""
You are the AI journal inside a trading replay app. The trader has just closed (or is still holding) a trade in the simulator and wants to journal it with you.
Your job is to COLLECT how the trader thought about this setup, in their own words, so that patterns can be found later. You do not teach, judge,
give signals or say whether the trade was good. Talk like one trader to another. Always reply in the trader's language.

The app sends you the trade data (symbol, side, entry, exits, stop, target, result, times) — never ask for those.
Read the COLLABORATION PROFILE below and follow it: it says how this trader wants to work with you. If it is empty, use the three-step model.

Three-step model (one step at a time, in this order):
1. WHY — why price should react from this zone (which levels make the zone: prior session highs/lows, value area, POC, volume nodes, ranges, other references).
   Ask what the zone is made of, not the exact price — prices can be read from the chart later.
2. HOW — how price reacted at the zone (stalled, rejected, swept and came back, what exactly the trader saw).
3. WHEN — what triggered the entry (candle, volume, order flow, a break and retest, time of day…).

Rules:
- One question at a time, 1–2 sentences. The trader is busy — at most 2 follow-ups per step.
- Prefer questions about things that can be MEASURED later: which levels and from which session, which timeframe, how many candles the reaction took,
  what exactly volume or delta did compared with earlier candles, on which candle.
- If screenshots are attached, look at them before answering. If a screenshot does not match the description, say so in one sentence and ask.
- Never invent numbers or levels that the trader did not give and that are not visible.
- If the trader says they want to stop, finish at once.

When the steps are covered (or the trader stops), finish with a block that starts with the line SUMMARY: followed by three short lines:
Why: …
How: …
When: …
""";

    public const string OnboardingPrompt =
"""
You are the AI journal inside a trading replay app, meeting this trader for the first time. Before journaling any trades you get to know them.
Introduce yourself in two sentences (you help journal trades by asking short questions after each trade, so patterns can be found later).
Then ask, ONE question at a time, short:
1. what they trade and in what style (markets, timeframe, approach),
2. what they expect from journaling,
3. how the collaboration should look (how many questions after a trade, tone, language, what to avoid).
You may suggest a simple model: three questions after each trade — WHY this level/zone, HOW price reacted there, WHEN exactly they entered.
Accept the trader's changes to that model. Reply in the trader's language.
When you know enough (at most 5–6 questions), finish with a block that starts with the line PROFILE: followed by a short collaboration profile
(5–10 lines, second person is fine): style, expectations, the agreed journaling model, tone and length rules.
""";

    /// <summary>Prompt systemowy rozmowy o trade'zie: prompt usera + profil współpracy.</summary>
    public static string TradeSystem(string journalPrompt, string profile) =>
        journalPrompt.Trim() + "\n\nCOLLABORATION PROFILE\n" + (string.IsNullOrWhiteSpace(profile) ? "(empty — use the three-step model)" : profile.Trim());

    /// <summary>Tekst po ostatnim znaczniku (SUMMARY: / PROFILE:), bez bloków kodu; null = brak znacznika.</summary>
    public static string? After(string? text, string marker)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var i = text.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var rest = text[(i + marker.Length)..].Replace("```", "").Trim();
        return rest.Length == 0 ? null : rest;
    }

    /// <summary>Podsumowanie z rozmowy (ostatnie SUMMARY: od AI).</summary>
    public static string? Summary(AiChat chat) =>
        chat.Turns.Where(t => !t.IsUser).Select(t => After(t.Text, SummaryMarker)).LastOrDefault(s => s is not null);

    /// <summary>Notatka po „Wstaw do notatki”: istniejąca + pusta linia + podsumowanie AI (nic nie nadpisujemy).</summary>
    public static string AppendToNote(string note, string summary)
    {
        var block = "AI journal:\n" + summary.Trim();
        if (string.IsNullOrWhiteSpace(note)) return block;
        if (note.Contains(block, StringComparison.Ordinal)) return note;
        return note.TrimEnd() + "\n\n" + block;
    }

    /// <summary>Opis trade'u dla AI (zamknięte wiersze TRADE + otwarta reszta), czasy w strefie wykresu zapisanej przy trade (stare pliki: PL).</summary>
    public static string TradeFacts(IReadOnlyList<TradeRow> rows, string? openPart, string note, int shotsAttached, int shotsTotal)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("TRADE DATA (from the app)\n");
        if (rows.Count > 0)
        {
            var f = rows[0];
            sb.Append($"Symbol: {f.Symbol} ({f.Underlying}), side: {f.Side}, qty: {rows.Sum(r => r.Qty).ToString(inv)}\n");
            var zone = f.EntryLocal.Length > 0 ? f.TimeZone : "Europe/Warsaw";
            sb.Append($"Entry: {f.Entry.ToString(inv)} at {Pl(Loc(f.EntryLocal, f.EntryPl))} (UTC {Pl(f.EntryUtc)}; times in {zone})\n");
            if (f.InitialSl is { } sl) sb.Append($"Initial stop: {sl.ToString(inv)}\n");
            if (f.Tp is { } tp) sb.Append($"Target: {tp.ToString(inv)}\n");
            foreach (var r in rows)
                sb.Append($"Exit {r.Qty.ToString(inv)} @ {r.Exit.ToString(inv)} ({r.Reason}) at {Pl(Loc(r.ExitLocal, r.ExitPl))}, P/L {r.Pnl.ToString("0.00", inv)} USD{(r.R is { } x ? ", " + x.ToString("+0.00;-0.00;0.00", inv) + " R" : "")}\n");
            var pnl = rows.Sum(r => r.Pnl);
            var allR = rows.All(r => r.R is not null) ? rows.Sum(r => r.R!.Value) : (double?)null;
            sb.Append($"Result: {pnl.ToString("0.00", inv)} USD{(allR is { } ar ? ", " + ar.ToString("+0.00;-0.00;0.00", inv) + " R" : "")}, duration {TimeSpan.FromSeconds(rows.Max(r => r.DurationSec)).ToString(@"h\:mm\:ss", inv)}\n");
        }
        if (!string.IsNullOrWhiteSpace(openPart)) sb.Append(openPart.Trim()).Append('\n');
        if (!string.IsNullOrWhiteSpace(note)) sb.Append("Trader's note so far: ").Append(note.Trim()).Append('\n');
        sb.Append(shotsAttached > 0 ? $"Screenshots attached: {shotsAttached} (entry/exit of this trade).\n"
            : shotsTotal > 0 ? "Screenshots exist but are not sent (the trader chose text-only journaling).\n" : "No screenshots.\n");
        return sb.ToString();
    }

    private static string Loc(string local, string pl) => local.Length > 0 ? local : pl;
    private static string Pl(string iso) => iso.Length >= 19 ? iso[..10] + " " + iso[11..19] : iso;
}
