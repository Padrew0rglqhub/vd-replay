using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using VdReplay.Core.Charting;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.Core.Trading;

/// <summary>Konto SIM sesji: saldo startowe i prowizja za kontrakt i stronę (USD).</summary>
public sealed class SimAccount
{
    public const double DefaultStartBalance = 50_000;
    public double StartBalance { get; set; } = DefaultStartBalance;
    public double Commission { get; set; }
    /// <summary>Poślizg w tickach (market/stop/SL); brak w starych plikach = 0.</summary>
    public int SlippageTicks { get; set; }

    /// <summary>Specyfikacja kontraktu z prowizją tego konta.</summary>
    public ContractSpec Spec(string symbol) { var c = Contracts.Get(symbol); return c with { Commission = Commission > 0 || c.Commission <= 0 ? Commission : c.Commission }; }
}

/// <summary>Plik sim.json sesji: konto + pełny stan brokera z dziennikiem (do kontynuacji i cofania).</summary>
public sealed class SimSessionFile
{
    public int Version { get; set; } = 1;
    public SimAccount Account { get; set; } = new();
    public SimBrokerData Broker { get; set; } = new();
    /// <summary>Zrzuty i notatki (e6e); brak w starych plikach = pusty.</summary>
    public TradeNotebook Notebook { get; set; } = new();
}

/// <summary>
/// Zapis symulatora obok session.json: &lt;data&gt;/sessions/&lt;id&gt;/sim.json (stan do kontynuacji) i trades.json
/// (eksport zamkniętych trade'ów pod /backtest — czytelny z zewnątrz, czasy w UTC i PL).
/// </summary>
public static class SimStore
{
    public const string SimFile = "sim.json";
    public const string TradesFile = "trades.json";
    public const string TradesFormat = "vd-replay-trades/2";
    public const string TradesFormatV1 = "vd-replay-trades/1";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
    private static readonly JsonSerializerOptions ExportJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private static readonly JsonSerializerOptions ReadExportJson = new(ExportJson) { PropertyNameCaseInsensitive = true };

    public static SimSessionFile? Load(string sessionDir)
    {
        try
        {
            var p = Path.Combine(sessionDir, SimFile);
            if (!File.Exists(p)) return null;
            var f = JsonSerializer.Deserialize<SimSessionFile>(File.ReadAllText(p), Json);
            if (f is not null) { f.Notebook ??= new(); f.Notebook.AiSummaries ??= []; }
            return f;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    /// <summary>Czyta trades.json w formacie /1 (bez zrzutów i notatek — puste) albo /2; inny format / błąd = null.</summary>
    public static TradesExport? LoadExport(string sessionDir)
    {
        try
        {
            var p = Path.Combine(sessionDir, TradesFile);
            if (!File.Exists(p)) return null;
            var e = JsonSerializer.Deserialize<TradesExport>(File.ReadAllText(p), ReadExportJson);
            if (e is null || (e.Format != TradesFormat && e.Format != TradesFormatV1)) return null;
            e.Session ??= new(); e.Trades ??= [];
            e.Session.Note ??= ""; e.Session.Shots ??= [];
            foreach (var t in e.Trades) { t.Shots ??= []; t.Note ??= ""; }
            return e;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    /// <summary>Zapisuje sim.json i trades.json (atomowo: plik tymczasowy + przeniesienie).</summary>
    public static void Save(string sessionDir, SimAccount account, SimBroker broker, string sessionId = "", string sessionName = "", TradeNotebook? notebook = null)
    {
        Directory.CreateDirectory(sessionDir);
        notebook ??= new();
        WriteAtomic(Path.Combine(sessionDir, SimFile), JsonSerializer.Serialize(new SimSessionFile { Account = account, Broker = broker.ToData(), Notebook = notebook }, Json));
        WriteAtomic(Path.Combine(sessionDir, TradesFile), JsonSerializer.Serialize(Export(account, broker, sessionId, sessionName, notebook), ExportJson));
    }

    public static TradesExport Export(SimAccount account, SimBroker broker, string sessionId, string sessionName, TradeNotebook? notebook = null)
    {
        notebook ??= new();
        var st = SimStats.Of(broker.History, broker.StartBalance);
        return new TradesExport
        {
            Format = TradesFormat,
            Session = new() { Id = sessionId, Name = sessionName, Note = notebook.SessionNote, Shots = notebook.SessionShots().Select(ShotRef.Of).ToList() },
            Account = new() { StartBalance = broker.StartBalance, Balance = broker.Balance, CommissionPerContractSide = account.Commission },
            Summary = new()
            {
                Trades = st.Trades, Wins = st.Wins, Losses = st.Losses, WinRate = st.WinRate, NetPnl = st.NetPnl, TotalR = st.TotalR,
                RTrades = st.RTrades, AvgR = st.AvgR, MaxDrawdown = st.MaxDrawdown,
                ProfitFactor = st.ProfitFactor is { } pf && double.IsFinite(pf) ? pf : null,
            },
            Trades = broker.History.Select(h => TradeRow.Of(h, broker.Spec(h.Symbol), notebook)).ToList(),
            Prop = PropExport.Of(broker),
        };
    }

    private static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Czas ISO 8601 w UTC (z „Z”), w czasie polskim i w strefie wykresu (z przesunięciem), z milisekundami.</summary>
    public static string IsoUtc(long us) => MarketTime.Epoch.AddTicks(us * 10).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    public static string IsoPl(long us) => IsoIn(us, MarketTime.Warsaw);
    public static string IsoLocal(long us) => IsoIn(us, MarketTime.Display);
    public static string IsoIn(long us, TimeZoneInfo tz)
    {
        var utc = MarketTime.Epoch.AddTicks(us * 10);
        var off = tz.GetUtcOffset(utc);
        return new DateTimeOffset(utc.Add(off).Ticks, off).ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
    }
}

public sealed class TradesExport
{
    public string Format { get; set; } = "";
    public SessionRef Session { get; set; } = new();
    public AccountRef Account { get; set; } = new();
    public SummaryRef Summary { get; set; } = new();
    public List<TradeRow> Trades { get; set; } = [];
    /// <summary>Tryb prop (e7c): zasady, status, zdarzenia; null = wyłączony. Pozostałe pola /2 bez zmian.</summary>
    public PropExport? Prop { get; set; }

    public sealed class SessionRef
    {
        public string Id { get; set; } = ""; public string Name { get; set; } = "";
        /// <summary>Notatka sesji (/2).</summary>
        public string Note { get; set; } = "";
        /// <summary>Zrzuty ręczne bez trade'u (/2).</summary>
        public List<ShotRef> Shots { get; set; } = [];
    }
    public sealed class AccountRef { public double StartBalance { get; set; } public double Balance { get; set; } public double CommissionPerContractSide { get; set; } }
    public sealed class SummaryRef
    {
        public int Trades { get; set; } public int Wins { get; set; } public int Losses { get; set; } public double WinRate { get; set; }
        public double NetPnl { get; set; } public double TotalR { get; set; } public int RTrades { get; set; } public double? AvgR { get; set; }
        public double MaxDrawdown { get; set; } public double? ProfitFactor { get; set; }
    }
}

/// <summary>Wiersz eksportu: pełne pola zamkniętego trade'u, czasy w µs, UTC i PL.</summary>
public sealed class TradeRow
{
    public string Id { get; set; } = "";
    public string TradeId { get; set; } = "";
    public string Symbol { get; set; } = "";
    public string Underlying { get; set; } = "";
    public string Side { get; set; } = "";
    public int Qty { get; set; }
    public double Entry { get; set; }
    public double Exit { get; set; }
    public double? Sl { get; set; }
    public double? Tp { get; set; }
    public double? InitialSl { get; set; }
    public string Reason { get; set; } = "";
    public double Pnl { get; set; }
    public double? R { get; set; }
    public double? RiskUsd { get; set; }
    public double Commission { get; set; }
    public long EntryUs { get; set; }
    public long ExitUs { get; set; }
    public string EntryUtc { get; set; } = "";
    public string ExitUtc { get; set; } = "";
    public string EntryPl { get; set; } = "";
    public string ExitPl { get; set; } = "";
    /// <summary>Czas w strefie wykresu usera (zębatka „Chart time zone”) i jej id IANA — obok stałych pól PL (zgodność, /backtest).</summary>
    public string EntryLocal { get; set; } = "";
    public string ExitLocal { get; set; } = "";
    public string TimeZone { get; set; } = "";
    public double DurationSec { get; set; }
    /// <summary>Zrzuty TRADE (wejście, wyjścia wszystkich częściowych zamknięć, ręczne), ścieżki względne od katalogu sesji (/2).</summary>
    public List<ShotRef> Shots { get; set; } = [];
    /// <summary>Notatka TRADE — wspólna dla wszystkich wierszy tego tradeId (/2).</summary>
    public string Note { get; set; } = "";
    /// <summary>Podsumowanie AI journal (e6f, opcjonalne; null = brak). Format /2 bez zmian — stare pliki czytają się jak dotąd.</summary>
    public string? AiSummary { get; set; }

    public static TradeRow Of(ClosedTrade h, ContractSpec spec, TradeNotebook? notebook = null) => new()
    {
        Id = h.Id, TradeId = h.TradeId, Symbol = h.Symbol, Underlying = spec.Underlying, Side = h.Side == 1 ? "long" : "short", Qty = h.Qty,
        Entry = h.Entry, Exit = h.Exit, Sl = h.Sl, Tp = h.Tp, InitialSl = h.InitialSl, Reason = h.Reason.ToString().ToLowerInvariant(),
        Pnl = Math.Round(h.Pnl, 2), R = h.R is { } r ? Math.Round(r, 4) : null, RiskUsd = h.RiskUsd is { } k ? Math.Round(k, 2) : null,
        Commission = Math.Round(h.Commission, 2), EntryUs = h.EntryUs, ExitUs = h.ExitUs,
        EntryUtc = SimStore.IsoUtc(h.EntryUs), ExitUtc = SimStore.IsoUtc(h.ExitUs), EntryPl = SimStore.IsoPl(h.EntryUs), ExitPl = SimStore.IsoPl(h.ExitUs),
        EntryLocal = SimStore.IsoLocal(h.EntryUs), ExitLocal = SimStore.IsoLocal(h.ExitUs), TimeZone = MarketTime.IanaOf(MarketTime.Display),
        DurationSec = (h.ExitUs - h.EntryUs) / 1e6,
        Shots = notebook?.ShotsOf(h.TradeId).Select(ShotRef.Of).ToList() ?? [],
        Note = notebook?.NoteOf(h.TradeId) ?? "",
        AiSummary = notebook?.AiSummaryOf(h.TradeId),
    };
}

/// <summary>Zrzut w eksporcie: plik względem katalogu sesji, rodzaj, czas UTC i PL.</summary>
public sealed class ShotRef
{
    public string File { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Utc { get; set; } = "";
    public string Pl { get; set; } = "";

    public static ShotRef Of(ShotRecord s) => new() { File = s.File, Kind = s.Kind, Utc = SimStore.IsoUtc(s.Us), Pl = SimStore.IsoPl(s.Us) };
}
