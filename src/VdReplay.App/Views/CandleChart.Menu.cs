using System.Windows;
using System.Windows.Input;

namespace VdReplay.App.Views;

/// <summary>
/// Miejsce kliknięcia prawym przyciskiem na wykresie (menu PPM, e7h): świeca pod kursorem (indeks, czas otwarcia, czas następnej),
/// czy to najnowsza świeca, cena (tylko pole cen, zaokrąglona do ticka; w podoknie null) i id podokna wskaźnika (Delta / CVD).
/// </summary>
internal sealed record ChartMenuHit(Point At, int Index, long CandleSec, long? NextSec, bool Newest, bool InData, double? Price, double Tick, string? Pane);

public sealed partial class CandleChart
{
    /// <summary>PPM na pustym miejscu wykresu (nie na rysunku, poziomie trade'u ani legendzie) — karta wykresu otwiera menu.</summary>
    internal event Action<ChartMenuHit>? MenuRequested;

    /// <summary>Opis miejsca pod <paramref name="p"/>; null = poza polem wykresu (osie) albo brak danych.</summary>
    internal ChartMenuHit? MenuHitAt(Point p)
    {
        if (_n == 0 || !_frOk || p.X < 0 || p.X >= PlotW || p.Y < 0 || p.Y > PlotH) return null;
        var i = IndexAtX(p.X);
        var inData = i >= 0 && i < _n;
        var k = Math.Clamp(i, 0, _n - 1);
        double? price = null;
        string? pane = null;
        if (p.Y <= _fr.Ph)
        {
            var raw = _fr.Lo + (_fr.Ph - p.Y) / _fr.Ph * (_fr.Hi - _fr.Lo);
            price = Math.Round(raw / Tick) * Tick;
        }
        else if (PaneAt(p.Y) is var pk and >= 0) pane = _panesDrawn[pk];
        return new ChartMenuHit(p, i, _c[k].Time, k + 1 < _n ? _c[k + 1].Time : null, k == _n - 1, inData, price, Tick, pane);
    }

    /// <summary>Kliknięty punkt ma własne menu albo akcję (rysunek, poziom trade'u, wiersz legendy) — menu wykresu się nie otwiera.</summary>
    private bool OwnsRightClick(Point p) =>
        LegendHitTest(p).Id is not null || TradeLevelAt(p) is not null || (SpaceAt(p) is not null && DrawingHit(p).Item1 is not null);

    private bool MenuRightUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (MenuRequested is null || OwnsRightClick(p) || MenuHitAt(p) is not { } hit) return false;
        MenuRequested(hit);
        return true;
    }

    /// <summary>„Reset chart view”: autoskala ceny i domyślny zoom (ostatnie świece), jak po otwarciu wykresu.</summary>
    internal void ResetView()
    {
        _resetPending = true; _auto = true;
        InvalidateVisual();
    }
}
