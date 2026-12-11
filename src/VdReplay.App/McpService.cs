using System.IO;
using System.Net.Sockets;
using System.Windows.Threading;
using VdReplay.App.Views;
using VdReplay.Core.Calendar;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Drawing;
using VdReplay.Core.Mcp;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Serwer MCP aplikacji (e6g): start/stop wg zębatka AI, status na listwie i w zębatka, most <see cref="IVdrHost"/> do stanu apki.
/// Narzędzia działają na wątku puli — stan replaya, notatki i rysunki czytane/zmieniane na wątku UI (Dispatcher), dane rynku liczone w tle.
/// Zleceń nie ma: host nie ma żadnej metody, która dotyka pozycji w SIM.
/// </summary>
public sealed class McpService : ObservableBase, IVdrHost
{
    private readonly AiService _ai;
    private readonly ChartWorkspace _ws;
    private readonly ReplayViewModel _rv;
    private readonly ChartDataService? _svc;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _tick;
    private McpServer? _server;
    private int _port;
    private string _token = "";
    private string? _error;

    public static McpService? Current { get; private set; }

    internal McpService(AiService ai, ChartWorkspace ws, ReplayViewModel rv, ChartDataService? svc, string dataDir)
    {
        _ai = ai; _ws = ws; _rv = rv; _svc = svc; DataDir = dataDir;
        Current = this;
        _ai.Changed += Apply;
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) => Raise(nameof(StatusText)), _ui);
        Apply();
    }

    private McpSettings S => _ai.Settings.Mcp;
    public string DataDir { get; }
    public bool Running => _server is { Running: true };
    public string Url => McpServer.Url(S.SafePort, S.EnsureTokenIfOn());

    /// <summary>Klient pytał w ciągu ostatnich 2 minut.</summary>
    public bool ClientActive => _server?.LastRequestUtc is { } t && DateTime.UtcNow - t < TimeSpan.FromMinutes(2);

    /// <summary>„MCP: off / listening :port / client connected / port busy”.</summary>
    public string StatusText => !S.On ? "MCP: off"
        : _error is not null ? "MCP: " + _error
        : !Running ? "MCP: starting…"
        : ClientActive ? $"MCP: client connected{(_server!.ClientName is { } n ? " · " + n : "")}"
        : $"MCP: listening :{_server!.Port}";

    public bool StatusVisible => S.On;
    public bool StatusIsError => S.On && _error is not null;

    /// <summary>Start/stop/restart według ustawień (po każdej zmianie w zębatka AI).</summary>
    public void Apply()
    {
        if (!S.On)
        {
            Stop();
        }
        else
        {
            var token = S.EnsureToken();
            var port = S.SafePort;
            if (!Running || port != _port || token != _token)
            {
                Stop();
                _port = port; _token = token;
                try
                {
                    var proto = new McpProtocol(VdrTools.All(this), a => _ai.Settings.Mcp.Allows(a), VdrTools.Instructions, "e6g");
                    var srv = new McpServer(proto, port, token);
                    srv.StateChanged += () => _ui.BeginInvoke(Refresh);
                    srv.Start();
                    _server = srv; _error = null;
                    _tick.Start();
                }
                catch (SocketException ex)
                {
                    _error = ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? $"port {port} is busy — pick another" : "cannot listen: " + ex.Message;
                    CrashLog.Write("MCP start", ex);
                }
            }
        }
        Refresh();
    }

    private void Stop()
    {
        _server?.Dispose();
        _server = null; _error = null;
        _tick.Stop();
    }

    private void Refresh() { Raise(nameof(StatusText)); Raise(nameof(StatusVisible)); Raise(nameof(StatusIsError)); StatusChanged?.Invoke(); }
    public event Action? StatusChanged;

    public void Dispose() { _ai.Changed -= Apply; Stop(); if (Current == this) Current = null; }

    // ───────────────────────── IVdrHost: odczyt ─────────────────────────
    private T Ui<T>(Func<T> f) => _ui.CheckAccess() ? f() : _ui.Invoke(f);

    public VdrState State() => Ui(() =>
    {
        var s = _rv.Active;
        var charts = _ws.Charts.Select(c => new VdrChart(c.Id, c.Instrument.UiName, c.IsTpo ? "TPO" : c.Interval.Label, c.Mode == SessionMode.Rth ? "RTH" : "ETH",
            c.IsTpo, c == _ws.Active, c.Indicators.Clone(), c.Va.Clone(), c.FootprintEnabled)).ToList();
        return new VdrState(s?.Id, s?.Name, s is null ? 0 : _rv.TimeUs, _rv.Speed, _rv.IsPlaying, charts);
    });

    public TradesExport? OpenExport() => Ui(() =>
    {
        var hub = _ws.Trading;
        if (_rv.Active is not { } s || hub.Broker is not { } b) return null;
        return SimStore.Export(hub.Account, b, s.Id, s.Name, hub.Notebook);
    });

    public M1Bar[]? M1(Instrument inst)
    {
        var live = Ui(() => _ws.Charts.FirstOrDefault(c => c.Instrument == inst && c.M1.Length > 0)?.M1);
        return live ?? _svc?.LoadM1Shared(inst);
    }

    public long FirstTickSec(Instrument inst) => _svc?.FirstTickMinute(inst) ?? 0;

    /// <summary>Ticki dnia: z pamięci sklepu footprintu albo wczytane w tle (czekamy najwyżej 30 s).</summary>
    public VdReplay.Core.Depth.DepthStore? Depth => DepthHub.Store;

    // ───────────────────────── IVdrHost: dane (e7f) ─────────────────────────
    public string? ArchiveRoot => DataHub.ArchiveRoot.Length > 0 ? DataHub.ArchiveRoot : null;
    public void DataAdded(string instrument) => DataHub.DataAdded(instrument);
    public async Task<string> StartDukascopy(VdReplay.Core.Data.DukaSymbol symbol, DateOnly from, DateOnly to)
    {
        var err = await await _ui.InvokeAsync(() => DukaJob.StartAsync(symbol, from, to)).Task;
        if (err is not null) throw new McpToolException(err);
        return $"Downloading {symbol.Name} {from:yyyy-MM-dd} … {to:yyyy-MM-dd} in the background (asked by AI over MCP).";
    }
    public object? DataJob => DukaJob.Symbol is null ? null : new { symbol = DukaJob.Symbol, running = DukaJob.Running, progress = Math.Round(DukaJob.Progress, 3), status = DukaJob.Status };

    public TickDay? Ticks(Instrument inst, string utcDay)
    {
        if (_svc is null) return null;
        var store = _svc.Footprints(inst);
        if (!store.HasDay(utcDay)) return null;
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until)
        {
            if (store.TryGetTicks(utcDay, out var td)) return td;
            store.PrefetchTicks(utcDay);
            Thread.Sleep(50);
        }
        throw new McpToolException($"Tick data for {utcDay} is still loading — try again in a moment.");
    }

    public MacroCalendar? Calendar() => NewsCalendar.Get();

    public (byte[] Data, string Mime)? Image(string path) =>
        AiJournalView.Scaled(path, AiJournalView.ShotWidth) is { } b ? (b, "image/jpeg") : null;

    // ───────────────────────── IVdrHost: zapis i sterowanie ─────────────────────────
    private Task<T> UiAsync<T>(Func<T> f) => _ui.InvokeAsync(f).Task;

    public Task<string?> SetNote(string? tradeId, string text, bool replace) => UiAsync<string?>(() =>
    {
        var hub = _ws.Trading;
        if (hub.Broker is not { } b) return "No session is open.";
        static string Join(string old, string add) => old.Trim().Length == 0 ? add.Trim() : old.TrimEnd() + Environment.NewLine + Environment.NewLine + add.Trim();
        if (tradeId is null) hub.SetSessionNote(replace ? text.Trim() : Join(hub.Notebook.SessionNote, text));
        else
        {
            if (!TradeNotebook.TradeExists(b, tradeId)) return $"Trade '{tradeId}' is not in the open session (see vdr_trades).";
            hub.SetNote(tradeId, replace ? text.Trim() : Join(hub.Notebook.NoteOf(tradeId), text));
        }
        hub.SaveNotes();
        return null;
    });

    public Task<string?> Draw(VdrDrawing d) => UiAsync<string?>(() =>
    {
        if (_rv.Active is null) return "No session is open.";
        var now = McpMarket.FloorSec(_rv.TimeUs);
        var o = new DrawingObject { Id = _ws.Drawings.NextId(), By = "ai" };
        var label = "AI" + (d.Text.Length > 0 ? " · " + d.Text : "");
        switch (d.Type)
        {
            case "hline":
                o.Tool = DrawingTools.HLine; o.Points = [new DrawPoint(d.Time ?? now, d.Price)];
                o.Style.Text = label; o.Style.ShowLabel = true;
                break;
            case "rect":
                o.Tool = DrawingTools.Rect; o.Points = [new DrawPoint(d.Time!.Value, d.Price), new DrawPoint(d.Time2!.Value, d.Price2!.Value)];
                o.Style.Text = label; o.Style.Fill = true;
                break;
            default:
                o.Tool = DrawingTools.Text; o.Points = [new DrawPoint(d.Time!.Value, d.Price)];
                o.Style.Text = label;
                break;
        }
        _ws.Drawings.For(d.Symbol).Add(o);
        Notify(d.Symbol);
        return null;
    });

    public Task<int> ClearAiDrawings(string? symbol) => UiAsync(() =>
    {
        var n = 0;
        foreach (var (sym, list) in _ws.Drawings.BySymbol)
        {
            if (symbol is not null && !sym.Equals(symbol, StringComparison.OrdinalIgnoreCase)) continue;
            var k = list.RemoveAll(x => x.By == "ai");
            if (k > 0) { n += k; Notify(sym); }
        }
        return n;
    });

    private void Notify(string symbol)
    {
        if (_ws.Charts.FirstOrDefault(c => c.Instrument.UiName == symbol) is { } c) c.DrawingsChanged();
        else _ws.PanelTouched();
    }

    // ───────────────────────── IVdrHost: własne wskaźniki (e6h) ─────────────────────────
    public VdReplay.Core.Custom.CustomCatalog? Custom => CustomHub.Catalog;

    public Task<string> AddCustomIndicator(string name, int? chart, IReadOnlyDictionary<string, string> inputs) => UiAsync(() =>
    {
        var c = (chart is { } id ? _ws.Charts.FirstOrDefault(x => x.Id == id) : _ws.Active) ?? throw new McpToolException(chart is null ? "No active chart." : $"No chart {chart} (see vdr_status).");
        if (c.IsTpo) throw new McpToolException("A TPO chart has no indicators.");
        var cid = VdReplay.Core.Custom.CustomCatalog.Id(name);
        var was = c.Indicators.IsAdded(cid);
        c.Indicators.Add(cid);
        var st = c.Indicators.CustomState(cid)!;
        foreach (var (k, v) in inputs) st.Inputs[k] = v;
        c.IndicatorsChanged();
        return (was ? "Updated" : "Added") + $" '{name}' on chart {c.Id} ({c.Instrument.UiName} {c.Interval.Label})" + (inputs.Count > 0 ? " with " + string.Join(", ", inputs.Select(kv => kv.Key + "=" + kv.Value)) : "") + ".";
    });

    public Task<string> RemoveCustomIndicator(string name, int? chart) => UiAsync(() =>
    {
        var cid = VdReplay.Core.Custom.CustomCatalog.Id(name);
        var list = _ws.Charts.Where(c => (chart is null || c.Id == chart) && c.Indicators.IsAdded(cid)).ToList();
        foreach (var c in list) c.RemoveIndicator(cid);
        return list.Count == 0 ? $"'{name}' was not on {(chart is null ? "any chart" : "chart " + chart)}." : $"Removed '{name}' from chart(s) {string.Join(", ", list.Select(c => c.Id))}.";
    });

    public async Task<string> Replay(string action, long? targetSec, double? speed)
    {
        var op = await _ui.InvokeAsync(() =>
        {
            if (_rv.Active is null) throw new McpToolException("No session is open.");
            switch (action)
            {
                case "play": if (!_rv.IsPlaying) _rv.TogglePlay(); return Task.FromResult(_rv.IsPlaying ? "Playing." : "Cannot play now (loading or end of data).");
                case "pause": _rv.Pause(); return Task.FromResult("Paused.");
                case "speed":
                    var s = Math.Clamp(speed ?? 1, 1, 300);
                    _rv.SetSpeed(s); return Task.FromResult($"Speed {s:0.##}×.");
                case "step": _rv.StepTickCommand.Execute(null); return Task.FromResult("Stepped one tick.");
                case "step_candle": _rv.StepCandleCommand.Execute(null); return Task.FromResult("Stepped to the next candle.");
                default:
                    var target = targetSec!.Value * 1_000_000L;
                    if (target <= _rv.TimeUs) throw new McpToolException("Jumping back is not possible — only forward (later than the current replay time).");
                    return JumpAsync(target);
            }
        });
        var msg = await op;
        var now = Ui(() => _rv.TimeUs);
        return msg + " Replay time: " + McpMarket.Utc(McpMarket.FloorSec(now)) + " (UTC).";
    }

    private async Task<string> JumpAsync(long target) { await _rv.JumpToAsync(target); return "Jumped."; }
}

internal static class McpSettingsExt
{
    /// <summary>Token tylko, gdy serwer włączony (wyłączony = pusty adres do pokazania).</summary>
    public static string EnsureTokenIfOn(this McpSettings s) => s.On ? s.EnsureToken() : (s.Token.Length > 0 ? s.Token : "<token>");
}
