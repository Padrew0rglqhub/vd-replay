using System.Windows.Controls;

namespace VdReplay.App.Views;

public partial class MainShell : UserControl
{
    public MainShell()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachBar();
    }

    // ───────────────────────── jeden pasek rysunków dla całego okna ─────────────────────────
    private DrawingToolbar? _bar;
    private ChartWorkspace? _ws;

    /// <summary>Wspólny pasek rysunków (rysuje na aktywnym panelu).</summary>
    internal DrawingToolbar? DrawBar => _bar;

    private ShellViewModel? _shell;

    private void AttachBar()
    {
        if (_ws is not null) { _ws.ActiveChanged -= Retarget; _ws.ActivePanelChanged -= Retarget; _ws.LayoutChanged -= Retarget; }
        if (_shell is not null) _shell.DrawBarModeChanged -= PlaceBar;
        _shell = DataContext as ShellViewModel;
        if (_shell is not null) _shell.DrawBarModeChanged += PlaceBar;
        _ws = _shell?.Charts;
        if (_ws is null) return;
        _ws.ActiveChanged += Retarget; _ws.ActivePanelChanged += Retarget; _ws.LayoutChanged += Retarget;
        Retarget();
    }

    /// <summary>Wykres, na którym rysuje pasek: aktywny panel, jeśli to wykres świecowy (TPO i Watchlist nie rysują).</summary>
    internal static ChartViewModel? DrawTarget(ChartWorkspace ws) => ws.ActivePanel is ChartViewModel { IsCandleChart: true } c ? c : null;

    private void Retarget()
    {
        if (_ws is null) return;
        var target = DrawTarget(_ws);
        if (_bar is null)
        {
            if ((target ?? _ws.Charts.FirstOrDefault()) is not { } first) return;
            _bar = new DrawingToolbar(first);
            DrawBarHost.Content = _bar;
            PlaceBar();
        }
        _bar.SetTarget(target);
    }

    /// <summary>Pasek przypięty (lewa kolumna) albo odpięty (nad wykresami): przenosi go między miejscami i układa wg ustawień. Lewa kolumna ma szerokość Auto,
    /// więc po odpięciu wykresy zajmują zwolnione miejsce.</summary>
    private void PlaceBar()
    {
        if (_bar is null) return;
        var floating = _shell?.DrawBarFloating == true;
        if (floating && _bar.Parent != DrawFloatHost) { DrawBarHost.Content = null; DrawFloatHost.Children.Add(_bar); }
        else if (!floating && _bar.Parent == DrawFloatHost) { DrawFloatHost.Children.Remove(_bar); DrawBarHost.Content = _bar; }
        DrawBarHost.Margin = floating ? new System.Windows.Thickness(0) : new System.Windows.Thickness(4, 0, 0, 4);
        _bar.Place = _shell;
    }

    /// <summary>Karta aktywnego wykresu (zrzuty i pomiary).</summary>
    internal ChartCardView ChartCard => ChartArea.ActiveCard;

    /// <summary>Wszystkie karty wykresów stojące w głównym oknie.</summary>
    internal IEnumerable<ChartCardView> Cards => ChartArea.Cards;

    internal PanelAreaView Area => ChartArea;
    internal TopBarView Bar => TopBar;
    internal Dashboard.DashboardView Dashboard => Sessions;
}
