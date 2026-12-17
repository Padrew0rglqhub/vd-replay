using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Mcp;

/// <summary>
/// Narzędzia MCP do danych (e7f): opis formatu (odczyt) oraz — za przełącznikiem zapisu — instrument z JSON, import pliku z dysku i pobieranie Dukascopy.
/// Wbudowanych instrumentów (archiwum CME) nie da się nadpisać; plik źródłowy importu nie jest zmieniany.
/// </summary>
public static class McpData
{
    /// <summary>Najdłuższy zakres jednego pobrania Dukascopy przez MCP (dni).</summary>
    public const int MaxFetchDays = 31;

    private static string? _doc;
    /// <summary>docs/DATA-FORMAT.md wbudowany w Core (ten sam tekst co w repo).</summary>
    public static string FormatDoc => _doc ??= ReadDoc();

    private static string ReadDoc()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DATA-FORMAT.md");
        if (s is null) return "";
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public const string FormatSummary =
        "VD Replay tick data: one parquet file per UTC day at <data>/tiki/<NAME>/YYYY-MM-DD.parquet with columns czas (timestamp, UTC, µs), cena (double), " +
        "wolumen (int64), agresor (string 'K' = buy at ask, 'S' = sell at bid, empty = unknown); optional bid/ask. Instrument = <data>/instruments/<NAME>.json " +
        "{name, tickSize, pointValue, currency, rthOpen, rthClose, sessionTimeZone | allDay, commission, dataKind 'trades'|'quotes'}. " +
        "The easiest way: vdr_data_import with a CSV/parquet file (time + price, or bid + ask; optional volume and side) — it validates, splits UTC days and creates the instrument. " +
        "Free CFD/FX/metal quotes: vdr_dukascopy_fetch. Order book (L2) data has its own format (docs/DEPTH-FORMAT.md). Full description: docs/DATA-FORMAT.md (full=true returns it).";

    public static IReadOnlyList<McpTool> Tools(IVdrHost h, Func<string, string, JsonObject, McpAccess, Func<McpArgs, CancellationToken, Task<McpResult>>, string[], McpTool> New, Func<(string, string, string)[], JsonObject> Schema) =>
    [
        New("vdr_data_format", "How to add market data to VD Replay: the tick file format (parquet per UTC day), the instrument JSON, import rules and the Dukascopy symbol list. full=true returns the whole docs/DATA-FORMAT.md.",
            Schema([("full", "boolean", "Return the full document (default: short summary).")]), McpAccess.Read, (a, ct) => Task.FromResult(Format(a)), []),
        New("vdr_instrument_add", "Create (or with replace=true change) a user instrument: <data>/instruments/<name>.json. Validated: name 1-16 chars (letters, digits, . _ -), not a built-in one that has archive data; MNQ/NQ/MES/ES/MGC/GC get CME defaults on import; tick_size and point_value > 0; session HH:mm with a time zone, or all_day. Data files go to <data>/tiki/<name>/.",
            Schema([("name", "string", "Instrument name, e.g. XAUUSD."), ("tick_size", "number", "Price step, e.g. 0.01."), ("point_value", "number", "Money per 1.0 price move per contract/lot."),
                ("currency", "string", "Currency of point_value (default USD)."), ("data_kind", "string", "trades (with aggressor side) or quotes (bid/ask, no side)."),
                ("rth_open", "string", "Session open HH:mm (default 09:30)."), ("rth_close", "string", "Session close HH:mm (default 16:00)."), ("session_time_zone", "string", "Zone of the session times (default America/New_York)."),
                ("all_day", "boolean", "24h session (FX, crypto)."), ("commission", "number", "Commission per contract and side (default 0)."), ("description", "string", "Description."),
                ("replace", "boolean", "Overwrite an existing user instrument of this name.")]),
            McpAccess.Write, (a, ct) => Task.FromResult(AddInstrument(h, a)), ["name", "tick_size", "point_value"]),
        New("vdr_data_import", "Import a tick file from disk (CSV or parquet) into a user instrument: columns are recognised by name (time/timestamp/ts, price or bid+ask, volume/size, side/aggressor), the whole file is validated first (bad time, unsorted rows, prices <= 0, negative volume → nothing written), then split into UTC day files. The source file is not changed. A new instrument needs tick_size (or 0 = guess) and point_value. Returns days, range, tick count and warnings.",
            Schema([("file", "string", "Full path of the CSV or parquet file."), ("instrument", "string", "Instrument name (existing user instrument or a new one)."),
                ("time_zone", "string", "Zone of times without offset in the file (default UTC)."), ("price_from", "string", "Without a price column: bid (default) or mid."),
                ("overwrite", "boolean", "Replace existing day files (default true)."), ("check_only", "boolean", "Only validate, write nothing."),
                ("tick_size", "number", "New instrument: price step (0 = guess from prices)."), ("point_value", "number", "New instrument: money per 1.0 price move."),
                ("currency", "string", "New instrument: currency (default USD)."), ("all_day", "boolean", "New instrument: 24h session (default true)."),
                ("rth_open", "string", "New instrument: session open HH:mm New York."), ("rth_close", "string", "New instrument: session close HH:mm New York."),
                ("data_kind", "string", "New instrument: trades or quotes (default: from the side column).")]),
            McpAccess.Write, (a, ct) => Task.Run(() => Import(h, a, ct), ct), ["file", "instrument"]),
        New("vdr_dukascopy_fetch", $"Download free Dukascopy tick quotes (bid/ask, no aggressor) for one symbol and a range of UTC days (max {MaxFetchDays} days; today is skipped) in the background. Days already downloaded are skipped. Progress: vdr_status 'download'. Symbols: "
            + string.Join(", ", Dukascopy.Symbols.Select(s => s.Name)) + ".",
            Schema([("symbol", "string", "Symbol, e.g. XAUUSD, NAS100, EURUSD."), ("from", "string", "First UTC day YYYY-MM-DD."), ("to", "string", "Last UTC day YYYY-MM-DD (default: from).")]),
            McpAccess.Write, (a, ct) => Fetch(h, a), ["symbol", "from"]),
    ];

    /// <summary>vdr_status: instrumenty (wbudowane i usera) z rodzajem danych i dniami plików.</summary>
    public static object InstrumentList(IVdrHost h) => Instrument.All.Select(i =>
    {
        var dir = i.TicksDir ?? (h.ArchiveRoot is { } r ? i.TickDir(r) : null);
        var days = dir is null ? [] : CacheBuilder.ListDays(dir);
        return new
        {
            name = i.UiName, builtIn = !i.IsUser, dataKind = i.HasTradeData ? "trades" : "quotes", tickSize = i.TickSize, pointValue = i.PointValue, currency = i.Currency,
            days = days.Count, firstDay = days.Count > 0 ? days[0].Day : null, lastDay = days.Count > 0 ? days[^1].Day : null,
        };
    }).ToList();

    private static McpResult Format(McpArgs a) =>
        a.Bool("full", false) && FormatDoc.Length > 0 ? McpResult.Text(FormatDoc)
        : McpResult.Data(new
        {
            summary = FormatSummary, document = "docs/DATA-FORMAT.md (VD Replay repository); full=true returns it",
            importColumns = new { time = TickImport.TimeNames, price = TickImport.PriceNames, bid = TickImport.BidNames, ask = TickImport.AskNames, volume = TickImport.VolNames, side = TickImport.AggrNames },
            dukascopy = Dukascopy.Symbols.Select(s => new { s.Name, s.Feed, s.Description, s.Multiplier, s.Currency }),
        });

    private static InstrumentDef Def(McpArgs a, string name, InstrumentDef? baseDef = null)
    {
        var d = baseDef ?? new InstrumentDef();
        d.Name = name;
        if (a.Num("tick_size") is { } ts) d.TickSize = ts;
        if (a.Num("point_value") is { } pv) d.PointValue = pv;
        if (a.Str("currency") is { Length: > 0 } c) d.Currency = c.Trim().ToUpperInvariant();
        if (a.Str("data_kind") is { Length: > 0 } k) d.DataKind = k.Trim().ToLowerInvariant();
        if (a.Str("rth_open") is { Length: > 0 } o) d.RthOpen = o.Trim();
        if (a.Str("rth_close") is { Length: > 0 } cl) d.RthClose = cl.Trim();
        if (a.Str("session_time_zone") is { Length: > 0 } z) d.SessionTimeZone = z.Trim();
        if (a.Has("all_day")) d.AllDay = a.Bool("all_day", false);
        if (a.Num("commission") is { } cm) d.Commission = cm;
        if (a.Str("description") is { Length: > 0 } ds) d.Description = ds.Trim();
        return d;
    }

    private static McpResult AddInstrument(IVdrHost h, McpArgs a)
    {
        var name = a.Req("name").Trim();
        if (Instrument.Find(name) is { IsUser: true } && !a.Bool("replace", false))
            throw new McpToolException($"Instrument '{name}' already exists. Pass replace=true to change it.");
        var d = Def(a, name);
        d.Source ??= "mcp";
        var err = InstrumentCatalog.Save(h.DataDir, d);
        if (err is not null) throw new McpToolException("Invalid instrument: " + err);
        h.DataAdded(name);
        var i = Instrument.Find(name)!;
        return McpResult.Data(new { ok = true, name, file = Path.Combine(InstrumentCatalog.Dir(h.DataDir), name + ".json"), dataFolder = i.TicksDir, dataKind = i.HasTradeData ? "trades" : "quotes" });
    }

    private static McpResult Import(IVdrHost h, McpArgs a, CancellationToken ct)
    {
        var file = a.Req("file").Trim().Trim('"');
        if (!Path.IsPathFullyQualified(file)) throw new McpToolException("'file' must be a full path.");
        if (!File.Exists(file)) throw new McpToolException($"File not found: {file}");
        var name = a.Req("instrument").Trim();
        var o = new ImportOptions { TimeZone = a.Str("time_zone"), PriceFrom = a.Str("price_from")?.Trim().ToLowerInvariant() == "mid" ? "mid" : "bid", Overwrite = a.Bool("overwrite", true) };
        ImportReport r;
        if (a.Bool("check_only", false)) r = TickImport.Check(file, o, ct);
        else
        {
            InstrumentDef? def = null;
            if (Instrument.Find(name) is not { IsUser: true })
            {
                if (a.Num("point_value") is null) throw new McpToolException($"'{name}' is a new instrument: give point_value (and tick_size, or 0 to guess).");
                def = Def(a, name, new InstrumentDef { AllDay = true, RthOpen = "09:30", RthClose = "16:00" });
                def.DataKind = a.Str("data_kind") is { Length: > 0 } k ? k.Trim().ToLowerInvariant() : null;
                def.Source = "import:" + Path.GetFileName(file);
                def.Description ??= "Imported from " + Path.GetFileName(file);
            }
            r = TickImport.Run(file, h.DataDir, name, def, o, ct);
            if (r.Ok && r.Written.Count > 0) h.DataAdded(name);
        }
        var days = r.Days.Select(kv => new { day = kv.Key, ticks = kv.Value }).ToList();
        return McpResult.Data(new
        {
            ok = r.Ok, written = r.Written.Count, instrument = name, folder = r.TargetDir, ticks = r.Ticks, firstUtc = r.First, lastUtc = r.Last,
            dayCount = days.Count, days = days.Count > 60 ? days.Take(30).Concat(days.TakeLast(30)).ToList() : days,
            hasSide = r.HasAggressor, hasBidAsk = r.HasBidAsk, suggestedTickSize = r.SuggestedTick, errors = r.Errors, warnings = r.Warnings,
        });
    }

    private static async Task<McpResult> Fetch(IVdrHost h, McpArgs a)
    {
        var sym = Dukascopy.Find(a.Req("symbol").Trim())
            ?? throw new McpToolException("Unknown symbol. Available: " + string.Join(", ", Dukascopy.Symbols.Select(s => s.Name)) + ".");
        static DateOnly Day(string s) => DateOnly.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
            : throw new McpToolException($"Bad day '{s}' (use YYYY-MM-DD).");
        var from = Day(a.Req("from"));
        var to = a.Str("to") is { Length: > 0 } t ? Day(t) : from;
        if (to < from) throw new McpToolException("'to' is before 'from'.");
        if (to.DayNumber - from.DayNumber + 1 > MaxFetchDays) throw new McpToolException($"At most {MaxFetchDays} days per call.");
        var msg = await h.StartDukascopy(sym, from, to);
        return McpResult.Data(new { started = true, symbol = sym.Name, feed = sym.Feed, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), message = msg, progress = "vdr_status → download" });
    }
}
