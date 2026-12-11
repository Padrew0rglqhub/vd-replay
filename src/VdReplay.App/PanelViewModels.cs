using System.Collections.ObjectModel;
using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Panel obszaru roboczego, który nie jest wykresem (Watchlist, Time &amp; Sales, Trade panel, DOM, Account overview / performance, News).</summary>
public abstract class PanelViewModel : ObservableBase, IDisposable
{
    protected PanelViewModel(ChartWorkspace owner, PanelSpec spec) { Owner = owner; Id = spec.Id; Kind = spec.Kind; }

    public ChartWorkspace Owner { get; }
    public int Id { get; }
    public string Kind { get; }
    public abstract string Title { get; }
    private bool _isActive;
    /// <summary>Ostatnio kliknięty panel (subtelna ramka).</summary>
    public bool IsActive { get => _isActive; internal set => Set(ref _isActive, value); }
    /// <summary>Czy wspólny pasek rysunków może rysować na tym panelu.</summary>
    public virtual bool CanDraw => false;

    public virtual PanelSpec ToSpec() => new() { Id = Id, Kind = Kind };
    private System.Windows.FrameworkElement? _view;
    /// <summary>Widok panelu — jeden na panel, przenoszony między oknami (jak karta wykresu).</summary>
    internal System.Windows.FrameworkElement View => _view ??= Views.PanelViews.For(this);
    internal virtual void NotifyFrame() { }
    public virtual void Dispose() { }

    public static PanelViewModel Create(ChartWorkspace owner, PanelSpec spec) => spec.Kind switch
    {
        PanelSpec.KindWatchlist => new WatchlistViewModel(owner, spec),
        PanelSpec.KindTradePanel => new TradePanelViewModel(owner, spec),
        PanelSpec.KindDom => new DomViewModel(owner, spec),
        PanelSpec.KindDomSurface => new DomSurfaceViewModel(owner, spec),
        PanelSpec.KindTimeSales => new TimeSalesViewModel(owner, spec),
        PanelSpec.KindAccount => new AccountOverviewViewModel(owner, spec),
        PanelSpec.KindPerformance => new PerformanceViewModel(owner, spec),
        PanelSpec.KindNews => new NewsViewModel(owner, spec),
        PanelSpec.KindAiAssistant => new AiAssistantViewModel(owner, spec),
        _ => new PlaceholderPanelViewModel(owner, spec),
    };
}

/// <summary>Trade panel (BRAIN na symulatorze) — stan w <see cref="ChartWorkspace.Trading"/>, ustawienia w ustawieniach aplikacji.</summary>
public sealed class TradePanelViewModel(ChartWorkspace owner, PanelSpec spec) : PanelViewModel(owner, spec)
{
    public override string Title => "Trade panel";
    /// <summary>Panel zamknięty — widok odpina się od symulatora.</summary>
    public event Action? Closed;
    public override void Dispose() => Closed?.Invoke();
}

/// <summary>DOM trader (drabinka na symulatorze z wbudowanym OE) — aktywny wykres wyznacza symbol.</summary>
public sealed class DomViewModel(ChartWorkspace owner, PanelSpec spec) : PanelViewModel(owner, spec)
{
    public override string Title => "DOM trader";
    public event Action? Closed;
    public override void Dispose() => Closed?.Invoke();
}

/// <summary>
/// DOM Surface: heatmapa księgi w czasie replaya z transakcjami, wolumenem i Order Book. Symbol = aktywny wykres;
/// ustawienia panelu zapisywane w workspace (<see cref="PanelSpec.Surface"/>).
/// </summary>
public sealed class DomSurfaceViewModel : PanelViewModel
{
    public DomSurfaceViewModel(ChartWorkspace owner, PanelSpec spec) : base(owner, spec)
    {
        Settings = spec.Surface?.Clone() ?? new VdReplay.Core.Depth.DomSurfaceSettings();
        Settings.Normalize();
    }

    public override string Title => "DOM Surface";
    public VdReplay.Core.Depth.DomSurfaceSettings Settings { get; }
    /// <summary>Nowa klatka replaya albo zmiana ustawień — przerysuj.</summary>
    public event Action? Frame;
    /// <summary>Zmiana ustawień (toolbar, Quick settings, okno ustawień): przerysowanie i zapis workspace.</summary>
    public event Action? SettingsChanged;

    public override PanelSpec ToSpec() => new() { Id = Id, Kind = Kind, Surface = Settings.Clone() };
    internal override void NotifyFrame() => Frame?.Invoke();

    public void Touch()
    {
        Settings.Normalize();
        SettingsChanged?.Invoke();
        Owner.PanelTouched();
    }
}

/// <summary>Panel nieznanego rodzaju: sam nagłówek i napis „Not implemented yet”.</summary>
public sealed class PlaceholderPanelViewModel(ChartWorkspace owner, PanelSpec spec) : PanelViewModel(owner, spec)
{
    public override string Title => Kind;
}

/// <summary>Wiersz watchlisty: symbol, ostatnia cena w czasie replaya, zmiana od otwarcia sesji ETH.</summary>
public sealed class WatchRow(string symbol) : ObservableBase
{
    private string _last = "—", _change = "";
    private bool _down;
    public string Symbol { get; } = symbol;
    public string Last { get => _last; set => Set(ref _last, value); }
    public string Change { get => _change; set => Set(ref _change, value); }
    public bool IsDown { get => _down; set => Set(ref _down, value); }
}

/// <summary>
/// Watchlist: symbole z archiwum (NQ, ES, MGC…); ceny tylko z zamkniętych minut do bieżącego czasu replaya (poza sesją — ostatnia minuta danych).
/// Klik w symbol zmienia symbol aktywnego wykresu (bez linkowania).
/// </summary>
public sealed class WatchlistViewModel : PanelViewModel
{
    private readonly Dictionary<string, M1Bar[]> _m1 = [];
    private readonly HashSet<string> _loading = [];
    private long _lastMinute = long.MinValue;
    private bool _disposed;
    /// <summary>Limit dni M1 przy wczytywaniu (tryb zrzutów bez pełnego cache).</summary>
    internal static int? MaxDays { get; set; }

    public WatchlistViewModel(ChartWorkspace owner, PanelSpec spec) : base(owner, spec)
    {
        var syms = spec.Symbols is { Count: > 0 } s ? s : Instrument.All.Select(i => i.UiName).ToList();
        foreach (var sym in syms.Select(x => Instrument.ByUiName(x).UiName).Distinct()) Rows.Add(new WatchRow(sym));
        Refresh(force: true);
    }

    public override string Title => "Watchlist";
    public ObservableCollection<WatchRow> Rows { get; } = [];
    /// <summary>Symbole z danych, których jeszcze nie ma na liście („+ add symbol”).</summary>
    public IEnumerable<string> Addable => Instrument.All.Select(i => i.UiName).Where(n => Rows.All(r => r.Symbol != n));

    public override PanelSpec ToSpec() => new() { Id = Id, Kind = Kind, Symbols = Rows.Select(r => r.Symbol).ToList() };

    public void Add(string symbol)
    {
        var inst = Instrument.All.FirstOrDefault(i => i.UiName == symbol);
        if (inst is null || Rows.Any(r => r.Symbol == inst.UiName)) return;
        Rows.Add(new WatchRow(inst.UiName));
        Raise(nameof(Addable));
        Refresh(force: true);
        Owner.PanelTouched();
    }

    public void RemoveRow(WatchRow row)
    {
        if (!Rows.Remove(row)) return;
        Raise(nameof(Addable));
        Owner.PanelTouched();
    }

    /// <summary>Klik w symbol: aktywny wykres przechodzi na ten symbol.</summary>
    public void Pick(WatchRow row) => Owner.RequestSymbol(row.Symbol);

    internal override void NotifyFrame() => Refresh(force: false);

    /// <summary>Przelicza ceny, gdy zmieniła się minuta replaya (albo na żądanie).</summary>
    internal void Refresh(bool force)
    {
        if (_disposed) return;
        var t = Owner.TimeUs;
        long? tSec = t > 0 ? t / 1_000_000 : null;
        var minute = tSec is { } s ? s / 60 : long.MaxValue;
        if (!force && minute == _lastMinute) return;
        _lastMinute = minute;
        foreach (var row in Rows)
        {
            if (!_m1.TryGetValue(row.Symbol, out var m1)) { Load(row.Symbol); if (!_m1.TryGetValue(row.Symbol, out m1)) continue; }
            var q = WatchQuotes.At(m1, tSec);
            if (q is not { } v) { row.Last = "—"; row.Change = ""; row.IsDown = false; continue; }
            const string fmt = "N2";
            row.Last = v.Last.ToString(fmt, CultureInfo.InvariantCulture);
            row.Change = (v.Change >= 0 ? "+" : "") + v.Change.ToString(fmt, CultureInfo.InvariantCulture) + "  " + (v.ChangePct >= 0 ? "+" : "") + v.ChangePct.ToString("0.00", CultureInfo.InvariantCulture) + "%";
            row.IsDown = v.Change < 0;
        }
    }

    private void Load(string symbol)
    {
        if (Owner.Data is not { } svc || !_loading.Add(symbol)) return;
        var inst = Instrument.ByUiName(symbol);
        if (Owner.SyncLoads)
        {
            try { _m1[symbol] = svc.LoadM1Shared(inst, maxDays: MaxDays); } catch (Exception ex) { CrashLog.Write("Watchlist " + symbol, ex); }
            return;
        }
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _ = Task.Run(() =>
        {
            try
            {
                var m1 = svc.LoadM1Shared(inst, maxDays: MaxDays);
                ui.BeginInvoke(() => { if (_disposed) return; _m1[symbol] = m1; Refresh(force: true); });
            }
            catch (Exception ex) { CrashLog.Write("Watchlist " + symbol, ex); }
        });
    }

    public override void Dispose() => _disposed = true;
}
