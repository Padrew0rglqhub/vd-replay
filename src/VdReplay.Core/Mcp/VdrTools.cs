using System.Text.Json.Nodes;
using VdReplay.Core.Calendar;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;
using Depth_ = VdReplay.Core.Depth;

namespace VdReplay.Core.Mcp;

/// <summary>Wykres w workspace (do vdr_status).</summary>
/// <remarks>Indicators / Va = kopie ustawień wykresu (do vdr_indicators); Footprint = footprint włączony.</remarks>
public sealed record VdrChart(int Id, string Symbol, string Interval, string Mode, bool Tpo, bool Active,
    OrderFlow.IndicatorSettings? Indicators = null, OrderFlow.VaSettings? Va = null, bool Footprint = false);

/// <summary>Stan apki w chwili zapytania. NowUs = czas replaya (0 = brak otwartej sesji).</summary>
public sealed record VdrState(string? SessionId, string? SessionName, long NowUs, double Speed, bool Playing, IReadOnlyList<VdrChart> Charts);

/// <summary>Rysunek AI (vdr_draw): pozioma linia, prostokąt albo tekst; czasy w s UTC.</summary>
public sealed record VdrDrawing(string Symbol, string Type, double Price, double? Price2, long? Time, long? Time2, string Text);

/// <summary>
/// Most między narzędziami MCP a aplikacją. Metody wołane z wątku puli; implementacja w aplikacji przenosi odczyt stanu na wątek UI.
/// Dane rynku (M1, ticki) zwraca w całości — obcinanie do czasu replaya robi <see cref="McpMarket"/>.
/// </summary>
public interface IVdrHost
{
    /// <summary>Katalog danych (sesje w &lt;data&gt;/sessions).</summary>
    string DataDir { get; }
    VdrState State();
    /// <summary>Bieżący eksport trade'ów otwartej sesji (jak trades.json, ale bez czekania na zapis); null = brak sesji.</summary>
    TradesExport? OpenExport();
    M1Bar[]? M1(Instrument inst);
    /// <summary>Pierwsza minuta z tickami (wcześniejsze minuty nie mają delty).</summary>
    long FirstTickSec(Instrument inst);
    /// <summary>Ticki dnia UTC (yyyy-MM-dd); null = brak danych.</summary>
    TickDay? Ticks(Instrument inst, string utcDay);
    MacroCalendar? Calendar();
    /// <summary>Zrzut zmniejszony do ≤ 1280 px (bajty + typ MIME); null = nie da się odczytać.</summary>
    (byte[] Data, string Mime)? Image(string path);

    /// <summary>Notatka trade'u (tradeId) albo sesji (null) w otwartej sesji; zwraca błąd albo null.</summary>
    Task<string?> SetNote(string? tradeId, string text, bool replace);
    Task<string?> Draw(VdrDrawing d);
    Task<int> ClearAiDrawings(string? symbol);
    /// <summary>play | pause | step | step_candle | jump (targetSec) | speed; zwraca opis wyniku albo rzuca <see cref="McpToolException"/>.</summary>
    Task<string> Replay(string action, long? targetSec, double? speed);

    /// <summary>Katalog własnych wskaźników (e6h); null = niedostępny.</summary>
    global::VdReplay.Core.Custom.CustomCatalog? Custom => global::VdReplay.Core.Custom.CustomCatalog.Current;
    /// <summary>Dodaje własny wskaźnik na wykres (null = aktywny) z parametrami; zwraca opis albo rzuca <see cref="McpToolException"/>.</summary>
    Task<string> AddCustomIndicator(string name, int? chart, IReadOnlyDictionary<string, string> inputs) => throw new McpToolException("Not available.");
    /// <summary>Usuwa własny wskaźnik z wykresu (null = ze wszystkich); zwraca opis.</summary>
    Task<string> RemoveCustomIndicator(string name, int? chart) => throw new McpToolException("Not available.");

    /// <summary>Dane księgi (e7d); null = brak.</summary>
    global::VdReplay.Core.Depth.DepthStore? Depth => null;

    /// <summary>Korzeń archiwum (pliki ticków wbudowanych NQ/ES/MGC); null = nieznany (e7f).</summary>
    string? ArchiveRoot => null;
    /// <summary>Nowe dane instrumentu (import / instrument) — apka przeładowuje listę i puste wykresy.</summary>
    void DataAdded(string instrument) { }
    /// <summary>Start pobierania Dukascopy w tle; zwraca opis albo rzuca <see cref="McpToolException"/>.</summary>
    Task<string> StartDukascopy(DukaSymbol symbol, DateOnly from, DateOnly to) => throw new McpToolException("Downloading is not available in this app.");
    /// <summary>Stan pobierania w tle (do vdr_status); null = nic nie trwa ani się nie skończyło.</summary>
    object? DataJob => null;
}

/// <summary>Narzędzia vdr_* serwera MCP VD Replay. Zleceń NIE ma — żadne narzędzie nie składa, nie zmienia ani nie zamyka pozycji.</summary>
public static class VdrTools
{
    public const string Instructions =
        "VD Replay is a market replay and trading simulator (built-in futures MNQ, ES, MGC plus the user's own instruments, e.g. Dukascopy CFD/FX quotes — see 'instruments' in vdr_status). The user replays a historical market bar by bar; " +
        "everything after the current replay time is the hidden future. These tools let you read the replay, the user's sessions, simulated trades, " +
        "screenshots and notes, and market data cut to the replay time — never ask for or guess what happened later. " +
        "Times: UTC ('Z') and the user's chart time zone ('local'; its IANA name is 'timeZone' in vdr_status); time arguments accept ISO 8601 with Z/offset (UTC) or without a zone (chart time zone). " +
        "There are NO order tools: you cannot place, change or close positions in the simulator, and you must not pretend to. " +
        "Instruments with dataKind 'quotes' have bid/ask quotes without the aggressor: no footprint, delta or CVD for them. " +
        "Writing notes/drawings/data (vdr_instrument_add, vdr_data_import, vdr_dukascopy_fetch), controlling the replay and creating custom C# indicators (vdr_indicator_*) only work when the user enabled them in VD Replay Settings → AI. " +
        "Help with analysis and journaling; this is education, not financial advice.";

    private const string SymbolDesc = "Market: MNQ, ES, MGC or a user instrument from vdr_status 'instruments' (default: the active chart's symbol).";
    private const string AfterDesc =
        "Lift the replay-time cut for post-hoc backtest analysis. Allowed ONLY together with session_id of a session that is NOT the open one and trade_id " +
        "of a CLOSED trade in it. While another session is open, data never goes past that open session's replay time.";

    public static IReadOnlyList<McpTool> All(IVdrHost h) =>
    [
        New("vdr_status", "Current state: open session, replay time (UTC and the user's chart time zone), speed, playing, charts in the workspace (symbol / interval / mode) and the active chart. " +
            "With prop mode on: 'prop' = challenge rules, status (active / locked / passed / failed), floor, distance to max loss, daily limit left, profit, trading days, best day % and events (read-only).",
            Schema(), McpAccess.Read, (a, ct) => Task.FromResult(Status(h))),
        New("vdr_sessions", "List of replay sessions: id, name, symbols, start and reached replay time, number of closed trades.",
            Schema(), McpAccess.Read, (a, ct) => Task.FromResult(Sessions(h))),
        New("vdr_trades", "Closed simulated trades of a session as in its trades.json (format vd-replay-trades/2): entry/exit, SL/TP, P&L, R, times, note, aiSummary, screenshot files. Default: the open session.",
            Schema(("session_id", "string", "Session id from vdr_sessions (default: open session).")), McpAccess.Read, (a, ct) => Task.FromResult(Trades(h, a))),
        New("vdr_screenshot", "Image of a trade screenshot (resized to max 1280 px). Only files listed in a session's trades (shots/...) are readable.",
            Schema(("file", "string", "Relative path from vdr_trades, e.g. shots/t3_e1_entry_w0.png."), ("session_id", "string", "Session id (default: open session).")),
            McpAccess.Read, (a, ct) => Task.FromResult(Screenshot(h, a)), "file"),
        New("vdr_notes", "Session note and trade notes (with AI journal summaries) of a session. Default: the open session.",
            Schema(("session_id", "string", "Session id (default: open session).")), McpAccess.Read, (a, ct) => Task.FromResult(Notes(h, a))),

        New("vdr_bars", "OHLCV candles (+ delta = buy − sell volume when the data has the aggressor) up to the replay time; the last candle is marked forming when its period is not over. Use count, or from/to.",
            Schema(("symbol", "string", SymbolDesc), ("interval", "string", "1m, 5m, 15m, 30m, 1h, 4h, 1D or custom like 90m/2h (default: active chart)."),
                ("count", "integer", "Number of latest candles (default 100, max 1000)."), ("from", "string", "Start time (ISO 8601)."), ("to", "string", "End time (ISO 8601)."),
                ("mode", "string", "ETH (default) or RTH."), ("after_session", "boolean", AfterDesc), ("session_id", "string", "See after_session."), ("trade_id", "string", "See after_session.")),
            McpAccess.Read, (a, ct) => Task.FromResult(Bars(h, a))),
        New("vdr_footprint", "Footprint: buy and sell (aggressor) volume at each price per candle, from ticks up to the replay time. Range max 2 UTC days; up to 120 candles / 4000 price rows (latest kept).",
            Schema(("symbol", "string", SymbolDesc), ("from", "string", "Start time (ISO 8601)."), ("to", "string", "End time (default: now in the replay)."),
                ("interval", "string", "Candle length, 1m to 4h (default 5m)."), ("after_session", "boolean", AfterDesc), ("session_id", "string", "See after_session."), ("trade_id", "string", "See after_session.")),
            McpAccess.Read, (a, ct) => Task.FromResult(Footprint(h, a)), "from"),
        New("vdr_profile", "Volume profile (volume at price) of a time range from ticks up to the replay time: POC, VAH, VAL (value area, default 70%) and rows (max 400, merged prices when wider). Range max 2 UTC days.",
            Schema(("symbol", "string", SymbolDesc), ("from", "string", "Start time (ISO 8601)."), ("to", "string", "End time (default: now in the replay)."),
                ("va_percent", "integer", "Value area percent (default 70)."), ("rows", "boolean", "Include the price rows (default true)."),
                ("after_session", "boolean", AfterDesc), ("session_id", "string", "See after_session."), ("trade_id", "string", "See after_session.")),
            McpAccess.Read, (a, ct) => Task.FromResult(Profile(h, a)), "from"),
        New("vdr_ticks", "Individual trades (time, price, size, aggressor side) from 'from', up to the replay time. Max 5000 per call; use next_from to continue. Range max 2 UTC days.",
            Schema(("symbol", "string", SymbolDesc), ("from", "string", "Start time (ISO 8601)."), ("to", "string", "End time (default: now in the replay)."),
                ("limit", "integer", "Max trades (default 500, max 5000)."), ("after_session", "boolean", AfterDesc), ("session_id", "string", "See after_session."), ("trade_id", "string", "See after_session.")),
            McpAccess.Read, (a, ct) => Task.FromResult(Ticks(h, a)), "from"),
        New("vdr_depth", "Order book (level 2) from recorded book data: resting bid/ask size per price at a time (default: the replay time, never later), top N levels per side. " +
            "With 'from': a summary of the range instead — every step_seconds the best bid/ask, summed size of the top N levels per side and the biggest level per side. Empty book = no data at that moment (gap in the recording). vdr_status tells which symbols have book data.",
            Schema(("symbol", "string", SymbolDesc), ("time", "string", "Time of the book (ISO 8601; default: now in the replay)."), ("levels", "integer", "Levels per side (default 10, max 40)."),
                ("from", "string", "Range start (ISO 8601) — summary mode."), ("to", "string", "Range end (default: now in the replay)."), ("step_seconds", "integer", "Summary step (default 60, min 1; max 500 rows)."),
                ("after_session", "boolean", AfterDesc), ("session_id", "string", "See after_session."), ("trade_id", "string", "See after_session.")),
            McpAccess.Read, (a, ct) => Task.FromResult(Depth(h, a))),
        New("vdr_levels", "Price levels known at the replay time: current/previous day, week, month open/high/low/middle (ETH and RTH, previous day also close), overnight high/low, previous RTH session value area (POC/VAH/VAL from ticks, when available).",
            Schema(("symbol", "string", SymbolDesc)), McpAccess.Read, (a, ct) => Task.FromResult(Levels(h, a))),
        New("vdr_indicators", "Indicators and overlays on the workspace charts: id, name with parameters, placement (main chart / own pane), hidden, settings and the value series it has. Visual-only items (volume profiles, TPO, footprint, time statistics, power trades) are listed with a note pointing to the tool that gives their data.",
            Schema(("chart", "integer", "Chart id from vdr_status (default: all charts).")), McpAccess.Read, (a, ct) => Task.FromResult(Indicators(h, a))),
        New("vdr_indicator_values", "Values of every series of one indicator (e.g. volume, delta, cumulative delta + MA, VWAP with std bands) per candle of the chart, computed only from data up to the replay time; the last candle is marked forming. Custom C# indicators (id custom:<name>) give one series per line. Use count (default 100, max 1000) or from/to.",
            Schema(("chart", "integer", "Chart id from vdr_status (default: active chart)."), ("indicator_id", "string", "Id from vdr_indicators, e.g. delta, cvd, volume, vwap1, cvwap2, custom:MA cross."),
                ("count", "integer", "Number of latest candles (default 100, max 1000)."), ("from", "string", "Start time (ISO 8601)."), ("to", "string", "End time (ISO 8601).")),
            McpAccess.Read, (a, ct) => Task.FromResult(IndicatorValues(h, a)), "indicator_id"),
        New("vdr_calendar", "US macro calendar (news). 'actual' is shown only for releases published before the replay time; later ones have published=false and no actual.",
            Schema(("from", "string", "Start (default: start of the replay day, chart time zone)."), ("to", "string", "End (default: end of the replay day, chart time zone)."),
                ("min_importance", "integer", "-1 all, 0 medium and high, 1 high only (default -1).")),
            McpAccess.Read, (a, ct) => Task.FromResult(Calendar(h, a))),

        New("vdr_set_note", "Write a note in the OPEN session: a trade note (trade_id) or the session note (session=true). Default mode append (adds below the user's text); replace only when the user explicitly asked.",
            Schema(("trade_id", "string", "Trade id (tradeId from vdr_trades)."), ("session", "boolean", "Write the session note instead of a trade note."),
                ("text", "string", "Text to write."), ("mode", "string", "append (default) or replace.")),
            McpAccess.Write, (a, ct) => SetNote(h, a), "text"),
        New("vdr_draw", "Draw on the charts of a symbol in the open session, marked 'AI': hline (price), rect (price, price2, time, time2) or text (price, time, text). Times ISO 8601.",
            Schema(("symbol", "string", SymbolDesc), ("type", "string", "hline, rect or text."), ("price", "number", "Price (hline, text; rect: one edge)."),
                ("price2", "number", "rect: the other edge."), ("time", "string", "text: anchor time; rect: start."), ("time2", "string", "rect: end."), ("text", "string", "Label (shown after 'AI · ').")),
            McpAccess.Write, (a, ct) => Draw(h, a), "type", "price"),
        New("vdr_clear_ai_drawings", "Remove all drawings made by AI (marked 'AI') in the open session; the user's own drawings stay.",
            Schema(("symbol", "string", "Only this symbol (default: all).")), McpAccess.Write, async (a, ct) => McpResult.Text($"Removed {await h.ClearAiDrawings(a.Str("symbol"))} AI drawing(s).")),
        New("vdr_replay", "Control the replay of the open session: play, pause, step (one tick), step_candle (to the next candle of the active chart), jump (forward only, to 'time'), speed (1-300).",
            Schema(("action", "string", "play, pause, step, step_candle, jump or speed."), ("time", "string", "jump: target time (ISO 8601), must be later than now."), ("speed", "number", "speed: multiplier 1-300.")),
            McpAccess.Control, (a, ct) => Replay(h, a), "action"),
        .. McpCustom.Tools(h, (n, d, s, acc, run, req) => New(n, d, s, acc, run, req), p => Schema(p)),
        .. McpData.Tools(h, (n, d, s, acc, run, req) => New(n, d, s, acc, run, req), p => Schema(p)),
    ];

    // ───────────────────────── schemat ─────────────────────────
    private static JsonObject Schema(params (string Name, string Type, string Desc)[] props) => Schema(props, []);
    private static McpTool WithReq(McpTool t, string[] req)
    {
        if (req.Length > 0) t.Schema["required"] = new JsonArray(req.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
        return t;
    }

    private static JsonObject Schema((string Name, string Type, string Desc)[] props, string[] _)
    {
        var p = new JsonObject();
        foreach (var (n, t, d) in props) p[n] = new JsonObject { ["type"] = t, ["description"] = d };
        return new JsonObject { ["type"] = "object", ["properties"] = p, ["additionalProperties"] = false };
    }

    // record z wymaganymi polami (rozszerzenie konstruktora, żeby lista narzędzi była czytelna)
    private static McpTool New(string name, string desc, JsonObject schema, McpAccess access, Func<McpArgs, CancellationToken, Task<McpResult>> run, params string[] req) =>
        WithReq(new McpTool(name, desc, schema, access, run), req);

    // ───────────────────────── odczyt ─────────────────────────
    private static long Sec(long us) => McpMarket.FloorSec(us);

    private static McpResult Status(IVdrHost h)
    {
        var s = h.State();
        var now = s.NowUs > 0 ? Sec(s.NowUs) : (long?)null;
        return McpResult.Data(new
        {
            session = s.SessionId is null ? null : new { id = s.SessionId, name = s.SessionName },
            replayTimeUtc = now is { } n ? McpMarket.Utc(n) : null,
            replayTimeLocal = now is { } m ? McpMarket.Local(m) : null, timeZone = McpMarket.Zone,
            speed = s.Speed, playing = s.Playing,
            charts = s.Charts.Select(c => new { c.Id, c.Symbol, c.Interval, c.Mode, type = c.Tpo ? "tpo" : "candles", c.Active }),
            note = s.SessionId is null ? "No session is open. Market tools need an open session (or after_session for another session's closed trade)." : null,
            prop = s.SessionId is null ? null : h.OpenExport()?.Prop,
            depth = DepthStatus(h, s),
            instruments = McpData.InstrumentList(h),
            download = h.DataJob,
        });
    }

    /// <summary>vdr_status: per symbol wykresów — czy są pliki księgi i czy jest stan na czas replaya.</summary>
    private static object? DepthStatus(IVdrHost h, VdrState s)
    {
        if (h.Depth is not { } store) return null;
        return s.Charts.Select(c => Instrument.ByUiName(c.Symbol)).DistinctBy(i => i.UiName).Select(i =>
        {
            var days = store.Days(i.DataName);
            bool? now = null;
            if (s.NowUs > 0 && days.Contains(Depth_.DepthStore.UtcDay(s.NowUs))) now = store.At(i.DataName, s.NowUs, 1) is not null;
            return new { symbol = i.UiName, data = i.DataName, daysWithData = days.Count, firstDay = days.Count > 0 ? days.First().ToString("yyyy-MM-dd") : null, lastDay = days.Count > 0 ? days.Last().ToString("yyyy-MM-dd") : null, bookAtReplayTime = now ?? false };
        }).ToList();
    }

    private static McpResult Depth(IVdrHost h, McpArgs a)
    {
        var inst = Symbol(h, a);
        var store = h.Depth ?? throw new McpToolException("Order book data is not available in this app.");
        var cut = Cutoff(h, a);
        var levels = a.Int("levels", 10, 1, 40);
        var sym = inst.DataName;
        var d = Dec(inst);
        object Lv(Depth_.DepthLevel l) => new { price = Math.Round(l.Price, d), size = l.Size, orders = l.Orders };
        if (store.Days(sym).Count == 0) throw new McpToolException($"No order book data for {inst.UiName} (files {sym}/YYYY-MM-DD.parquet, see docs/DEPTH-FORMAT.md).");
        if (a.Str("from") is not { Length: > 0 })
        {
            var t = a.Str("time") is { Length: > 0 } ts ? Math.Min(McpMarket.ParseTime(ts, "time") * 1_000_000L, cut) : cut;
            if (t >= long.MaxValue / 4) throw new McpToolException("Pass 'time' (no replay time to default to).");
            var b = store.At(sym, t, levels);
            return McpResult.Data(new
            {
                symbol = inst.UiName, data = sym, timeUtc = McpMarket.Utc(Sec(t)), timeLocal = McpMarket.Local(Sec(t)), dataUntilUtc = Until(cut),
                empty = b is null, snapshotUtc = b is null ? null : McpMarket.Utc(Sec(b.SnapshotUs)),
                bestBid = b?.BestBid, bestAsk = b?.BestAsk,
                bids = b?.Bids.Select(Lv).ToList() ?? [], asks = b?.Asks.Select(Lv).ToList() ?? [],
                note = b is null ? "No book at this moment (outside the recording or a gap)." : null,
            });
        }
        var r = Range(a, cut, 3600);
        var step = Math.Max(1, a.Int("step_seconds", 60, 1, 86400));
        var hi = Math.Min(r.To, Sec(Math.Min(cut, long.MaxValue / 4)));
        var rows = new List<object>();
        var truncated = false;
        for (var s = r.From; s <= hi; s += step)
        {
            if (rows.Count >= 500) { truncated = true; break; }
            var tu = Math.Min(s * 1_000_000L, cut);
            var b = store.At(sym, tu, levels);
            if (b is null) { rows.Add(new { t = McpMarket.Utc(s), empty = true }); continue; }
            var mb = b.Bids.Length > 0 ? b.Bids.MaxBy(x => x.Size) : default;
            var ma = b.Asks.Length > 0 ? b.Asks.MaxBy(x => x.Size) : default;
            rows.Add(new
            {
                t = McpMarket.Utc(s), empty = false, bestBid = b.BestBid, bestAsk = b.BestAsk,
                bidSize = b.Bids.Sum(x => x.Size), askSize = b.Asks.Sum(x => x.Size),
                biggestBid = b.Bids.Length > 0 ? Lv(mb) : null, biggestAsk = b.Asks.Length > 0 ? Lv(ma) : null,
            });
        }
        return McpResult.Data(new { symbol = inst.UiName, data = sym, levels, stepSeconds = step, fromUtc = McpMarket.Utc(r.From), toUtc = McpMarket.Utc(hi), dataUntilUtc = Until(cut), truncated, rows });
    }

    private static List<SessionInfo> AllSessions(IVdrHost h) => new SessionStore(h.DataDir).List();
    private static string Dir(IVdrHost h, string id) => Path.Combine(new SessionStore(h.DataDir).Root, id);

    private static McpResult Sessions(IVdrHost h)
    {
        var st = h.State();
        var list = AllSessions(h).Select(s =>
        {
            var open = s.Id == st.SessionId;
            var ex = open ? h.OpenExport() : SimStore.LoadExport(Dir(h, s.Id));
            var cursor = open && st.NowUs > 0 ? st.NowUs : s.CursorUs;
            return new
            {
                id = s.Id, name = s.Name, symbols = s.SymbolsLabel, open,
                startUtc = McpMarket.Utc(Sec(s.StartUs)), startLocal = McpMarket.Local(Sec(s.StartUs)),
                replayTimeUtc = McpMarket.Utc(Sec(cursor)), replayTimeLocal = McpMarket.Local(Sec(cursor)), timeZone = McpMarket.Zone,
                modifiedUtc = s.ModifiedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
                trades = ex?.Trades.Select(t => t.TradeId).Distinct().Count() ?? 0,
            };
        }).ToList();
        return McpResult.Data(new { sessions = list });
    }

    /// <summary>Sesja z argumentu (albo otwarta): id, katalog, czy otwarta.</summary>
    private static (string Id, string Dir, bool Open) Session(IVdrHost h, McpArgs a)
    {
        var st = h.State();
        var id = a.Str("session_id");
        if (string.IsNullOrWhiteSpace(id))
            return st.SessionId is { } o ? (o, Dir(h, o), true) : throw new McpToolException("No session is open. Pass session_id (see vdr_sessions).");
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..")) throw new McpToolException("Bad session_id.");
        if (id == st.SessionId) return (id, Dir(h, id), true);
        var dir = Dir(h, id);
        if (!File.Exists(Path.Combine(dir, "session.json"))) throw new McpToolException($"Session '{id}' not found (see vdr_sessions).");
        return (id, dir, false);
    }

    private static TradesExport Export(IVdrHost h, (string Id, string Dir, bool Open) s) =>
        (s.Open ? h.OpenExport() : SimStore.LoadExport(s.Dir)) ?? new TradesExport { Format = SimStore.TradesFormat, Session = new() { Id = s.Id } };

    private static McpResult Trades(IVdrHost h, McpArgs a) => McpResult.Data(Export(h, Session(h, a)));

    private static McpResult Notes(IVdrHost h, McpArgs a)
    {
        var e = Export(h, Session(h, a));
        return McpResult.Data(new
        {
            session = new { e.Session.Id, e.Session.Name, note = e.Session.Note },
            trades = e.Trades.GroupBy(t => t.TradeId).Select(g => new { tradeId = g.Key, symbol = g.First().Symbol, side = g.First().Side, note = g.First().Note, aiSummary = g.First().AiSummary })
                .Where(t => t.note.Length > 0 || t.aiSummary is not null),
        });
    }

    private static McpResult Screenshot(IVdrHost h, McpArgs a)
    {
        var s = Session(h, a);
        var file = a.Req("file").Replace('\\', '/').TrimStart('/');
        var e = Export(h, s);
        var known = e.Session.Shots.Select(x => x.File).Concat(e.Trades.SelectMany(t => t.Shots).Select(x => x.File)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shotsDir = Path.GetFullPath(Path.Combine(s.Dir, TradeNotebook.ShotsDir)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(s.Dir, file.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(shotsDir, StringComparison.OrdinalIgnoreCase) || !known.Contains(file))
            throw new McpToolException("Only screenshot files listed by vdr_trades (shots/...) of the session can be read.");
        if (!File.Exists(full)) throw new McpToolException("The screenshot file is missing on disk.");
        var img = h.Image(full) ?? throw new McpToolException("The screenshot cannot be read.");
        return McpResult.Image(img.Data, img.Mime, file);
    }

    // ───────────────────────── rynek ─────────────────────────
    private static Instrument Symbol(IVdrHost h, McpArgs a)
    {
        var s = a.Str("symbol");
        if (string.IsNullOrWhiteSpace(s))
            return h.State().Charts.FirstOrDefault(c => c.Active) is { } c ? Instrument.ByUiName(c.Symbol) : Instrument.Nq;
        s = s.Trim().ToUpperInvariant();
        return Instrument.All.FirstOrDefault(i => i.UiName == s || i.DataName == s || ("M" + i.UiName) == s) ?? Instrument.Find(s)
            ?? throw new McpToolException($"Unknown symbol '{s}'. Available: {string.Join(", ", Instrument.All.Select(i => i.UiName))}.");
    }

    /// <summary>
    /// Granica danych (µs): czas replaya otwartej sesji. after_session=true (tylko z session_id INNEJ sesji i trade_id jej ZAMKNIĘTEGO trade'u) znosi granicę,
    /// ale przy otwartej sesji i tak nie przekracza jej czasu replaya (przyszłość otwartej sesji zostaje ukryta).
    /// </summary>
    public static long Cutoff(IVdrHost h, McpArgs a)
    {
        var st = h.State();
        if (!a.Bool("after_session"))
        {
            if (st.SessionId is null || st.NowUs <= 0)
                throw new McpToolException("No replay session is open, so there is no replay time to cut data at. Open a session in VD Replay, or use after_session with session_id and trade_id of a closed trade from another session.");
            return st.NowUs;
        }
        var sid = a.Str("session_id");
        var tid = a.Str("trade_id");
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(tid)) throw new McpToolException("after_session needs session_id and trade_id (a closed trade of that session).");
        if (sid == st.SessionId) throw new McpToolException("after_session is not allowed for the open session — its future stays hidden.");
        var s = Session(h, a);
        var ex = SimStore.LoadExport(s.Dir);
        if (ex is null || !ex.Trades.Any(t => t.TradeId == tid || t.Id == tid)) throw new McpToolException($"Trade '{tid}' is not a closed trade of session '{sid}'.");
        return st.SessionId is not null && st.NowUs > 0 ? st.NowUs : long.MaxValue / 2;
    }

    private static (long From, long To) Range(McpArgs a, long cutUs, long defaultBackSec)
    {
        var nowSec = Sec(Math.Min(cutUs, long.MaxValue / 4));
        var to = a.Str("to") is { Length: > 0 } t ? McpMarket.ParseTime(t, "to") : nowSec;
        var from = a.Str("from") is { Length: > 0 } f ? McpMarket.ParseTime(f, "from") : to - defaultBackSec;
        if (from > to) throw new McpToolException("'from' is later than 'to'.");
        return (from, to);
    }

    private static int Dec(Instrument i) => McpMarket.Decimals(i.TickSize);

    private static M1Bar[] M1(IVdrHost h, Instrument i) => h.M1(i) is { Length: > 0 } m ? m : throw new McpToolException($"No data for {i.UiName}.");

    private static List<TickDay> TickDays(IVdrHost h, Instrument i, long from, long to, long cutUs)
    {
        var hi = Math.Min(to, Sec(Math.Min(cutUs, long.MaxValue / 4)));
        if (hi < from) return [];
        var res = new List<TickDay>();
        foreach (var d in McpMarket.TickDays(from, hi)) if (h.Ticks(i, d) is { } td) res.Add(td);
        return res;
    }

    private static McpResult Bars(IVdrHost h, McpArgs a)
    {
        var inst = Symbol(h, a);
        var cut = Cutoff(h, a);
        var ivText = a.Str("interval");
        if (string.IsNullOrWhiteSpace(ivText)) ivText = h.State().Charts.FirstOrDefault(c => c.Active && c.Symbol == inst.UiName)?.Interval ?? "5m";
        if (ChartInterval.TryParse(ivText, out var ivDefault, out _) && ivDefault.IsTickBased && string.IsNullOrWhiteSpace(a.Str("interval"))) ivText = "5m";   // domyślnie z wykresu V/T: czasowe 5m
        if (!ChartInterval.TryParse(ivText, out var iv, out _)) throw new McpToolException($"Bad interval '{ivText}'. Use e.g. 1m, 5m, 15m, 1h, 4h, 1D.");
        var mode = (a.Str("mode") ?? "ETH").Trim().Equals("RTH", StringComparison.OrdinalIgnoreCase) ? SessionMode.Rth : SessionMode.Eth;
        long? from = a.Str("from") is { Length: > 0 } f ? McpMarket.ParseTime(f, "from") : null;
        long? to = a.Str("to") is { Length: > 0 } t ? McpMarket.ParseTime(t, "to") : null;
        var bars = McpMarket.Bars(M1(h, inst), cut, iv, mode, inst, a.Int("count", 100, 1, McpMarket.MaxBars), from, to, Dec(inst));
        return McpResult.Data(new { symbol = inst.UiName, interval = iv.Label, mode = mode.ToString().ToUpperInvariant(), dataUntilUtc = Until(cut), count = bars.Count, bars });
    }

    private static string? Until(long cutUs) => cutUs >= long.MaxValue / 4 ? null : McpMarket.Utc(Sec(cutUs));

    private static McpResult Footprint(IVdrHost h, McpArgs a)
    {
        var inst = Symbol(h, a);
        if (!inst.HasTradeData) throw new McpToolException($"{inst.UiName} has quotes data (bid/ask, no aggressor): there is no footprint. Use vdr_bars or vdr_profile.");
        var cut = Cutoff(h, a);
        var r = Range(a, cut, 3600);
        var ivText = a.Str("interval") ?? "5m";
        if (!ChartInterval.TryParse(ivText, out var iv, out _)) throw new McpToolException($"Bad interval '{ivText}'.");
        var fp = McpMarket.Footprint(TickDays(h, inst, r.From, r.To, cut), r.From, r.To, cut, iv, inst.TickSize);
        return McpResult.Data(new { symbol = inst.UiName, tickSize = inst.TickSize, dataUntilUtc = Until(cut), fp.Interval, fp.Truncated, fp.Candles });
    }

    private static McpResult Profile(IVdrHost h, McpArgs a)
    {
        var inst = Symbol(h, a);
        var cut = Cutoff(h, a);
        var r = Range(a, cut, 3600);
        var p = McpMarket.Profile(TickDays(h, inst, r.From, r.To, cut), r.From, r.To, cut, inst.TickSize, a.Int("va_percent", 70, 1, 100), a.Bool("rows", true));
        return McpResult.Data(new { symbol = inst.UiName, fromUtc = McpMarket.Utc(r.From), toUtc = McpMarket.Utc(r.To), dataUntilUtc = Until(cut), profile = p });
    }

    private static McpResult Ticks(IVdrHost h, McpArgs a)
    {
        var inst = Symbol(h, a);
        var cut = Cutoff(h, a);
        var r = Range(a, cut, 300);
        var page = McpMarket.Ticks(TickDays(h, inst, r.From, r.To, cut), r.From, r.To, cut, a.Int("limit", 500, 1, McpMarket.MaxTicks));
        return McpResult.Data(new { symbol = inst.UiName, dataUntilUtc = Until(cut), page.Count, page.Truncated, nextFrom = page.NextFrom, page.Ticks });
    }

    private static McpResult Levels(IVdrHost h, McpArgs a)
    {
        var inst = Symbol(h, a);
        var cut = Cutoff(h, a);
        var m1 = M1(h, inst);
        var levels = McpMarket.Levels(m1, cut, inst);
        object? va = null;
        if (McpMarket.PreviousRth(m1, cut, inst) is { } pr)
        {
            try
            {
                var p = McpMarket.Profile(TickDays(h, inst, pr.From, pr.To, cut), pr.From, pr.To, cut, inst.TickSize, 70, rows: false);
                if (p.Poc is not null) va = new { fromUtc = McpMarket.Utc(pr.From), toUtc = McpMarket.Utc(pr.To), p.Poc, p.Vah, p.Val, p.VaPercent };
            }
            catch (McpToolException) { }
        }
        return McpResult.Data(new { symbol = inst.UiName, dataUntilUtc = Until(cut), levels, previousRthValueArea = va });
    }

    private static VdrChart Chart(IVdrHost h, McpArgs a, bool required)
    {
        var st = h.State();
        if (a.Num("chart") is { } id) return st.Charts.FirstOrDefault(c => c.Id == (int)id) ?? throw new McpToolException($"No chart {id} (see vdr_status).");
        return st.Charts.FirstOrDefault(c => c.Active) ?? st.Charts.FirstOrDefault() ?? throw new McpToolException("No charts.");
    }

    private static McpResult Indicators(IVdrHost h, McpArgs a)
    {
        var charts = a.Has("chart") ? [Chart(h, a, true)] : h.State().Charts;
        return McpResult.Data(new { charts = charts.Select(c => new { chart = c.Id, c.Symbol, c.Interval, c.Mode, indicators = McpIndicators.List(c, h.Custom) }) });
    }

    private static McpResult IndicatorValues(IVdrHost h, McpArgs a)
    {
        var c = Chart(h, a, false);
        if (c.Tpo) throw new McpToolException("TPO charts have no indicator series.");
        var cut = Cutoff(h, a);
        var inst = Instrument.ByUiName(c.Symbol);
        long? from = a.Str("from") is { Length: > 0 } f ? McpMarket.ParseTime(f, "from") : null;
        long? to = a.Str("to") is { Length: > 0 } t ? McpMarket.ParseTime(t, "to") : null;
        var r = McpIndicators.Values(c, a.Req("indicator_id").Trim(), M1(h, inst), cut, h.FirstTickSec(inst), a.Int("count", 100, 1, McpIndicators.MaxRows), from, to, h.Custom);
        return McpResult.Data(new { chart = c.Id, c.Symbol, r.Interval, c.Mode, indicator = r.Id, name = r.Name, dataUntilUtc = Until(cut), count = r.Rows.Count, rows = r.Rows });
    }

    private static McpResult Calendar(IVdrHost h, McpArgs a)
    {
        var st = h.State();
        if (st.SessionId is null || st.NowUs <= 0) throw new McpToolException("No replay session is open — the calendar needs a replay time to hide unpublished values.");
        var cal = h.Calendar() ?? throw new McpToolException("No calendar file (us-calendar.json) in the data folder.");
        var day = MacroCalendar.DayPlOf(Sec(st.NowUs));
        var (d0, d1) = MacroCalendar.DayBoundsPl(day);
        var from = a.Str("from") is { Length: > 0 } f ? McpMarket.ParseTime(f, "from") : d0;
        var to = a.Str("to") is { Length: > 0 } t ? McpMarket.ParseTime(t, "to") : d1;
        if (to - from > 62L * 86400) throw new McpToolException("Range too long: at most 62 days.");
        var rows = McpMarket.Calendar(cal, from, to, st.NowUs, a.Int("min_importance", -1, -1, 1));
        return McpResult.Data(new { replayTimeUtc = McpMarket.Utc(Sec(st.NowUs)), count = rows.Count, events = rows });
    }

    // ───────────────────────── zapis i sterowanie ─────────────────────────
    private static async Task<McpResult> SetNote(IVdrHost h, McpArgs a)
    {
        var text = a.Req("text");
        var mode = (a.Str("mode") ?? "append").Trim().ToLowerInvariant();
        if (mode is not ("append" or "replace")) throw new McpToolException("mode: append or replace.");
        var session = a.Bool("session");
        var tid = a.Str("trade_id");
        if (!session && string.IsNullOrWhiteSpace(tid)) throw new McpToolException("Give trade_id, or session=true for the session note.");
        var err = await h.SetNote(session ? null : tid, text, mode == "replace");
        return err is null ? McpResult.Text(session ? $"Session note {(mode == "replace" ? "replaced" : "appended")}." : $"Note of trade {tid} {(mode == "replace" ? "replaced" : "appended")}.") : McpResult.Error(err);
    }

    private static async Task<McpResult> Draw(IVdrHost h, McpArgs a)
    {
        var type = a.Req("type").Trim().ToLowerInvariant();
        if (type is not ("hline" or "rect" or "text")) throw new McpToolException("type: hline, rect or text.");
        var inst = Symbol(h, a);
        var price = a.Num("price") ?? throw new McpToolException("'price' is required.");
        long? t1 = a.Str("time") is { Length: > 0 } t ? McpMarket.ParseTime(t, "time") : null;
        long? t2 = a.Str("time2") is { Length: > 0 } u ? McpMarket.ParseTime(u, "time2") : null;
        var p2 = a.Num("price2");
        if (type == "rect" && (p2 is null || t1 is null || t2 is null)) throw new McpToolException("rect needs price, price2, time and time2.");
        if (type == "text" && (t1 is null || string.IsNullOrWhiteSpace(a.Str("text")))) throw new McpToolException("text needs price, time and text.");
        var err = await h.Draw(new VdrDrawing(inst.UiName, type, price, p2, t1, t2, (a.Str("text") ?? "").Trim()));
        return err is null ? McpResult.Text($"Drawn {type} on {inst.UiName} (marked AI).") : McpResult.Error(err);
    }

    private static async Task<McpResult> Replay(IVdrHost h, McpArgs a)
    {
        var action = a.Req("action").Trim().ToLowerInvariant();
        if (action is not ("play" or "pause" or "step" or "step_candle" or "jump" or "speed")) throw new McpToolException("action: play, pause, step, step_candle, jump or speed.");
        long? target = null;
        if (action == "jump") target = McpMarket.ParseTime(a.Req("time"), "time");
        double? speed = action == "speed" ? a.Num("speed") ?? throw new McpToolException("'speed' is required.") : null;
        return McpResult.Text(await h.Replay(action, target, speed));
    }
}
