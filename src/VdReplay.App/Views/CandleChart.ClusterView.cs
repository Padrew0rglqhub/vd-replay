using System.Diagnostics;
using System.Windows;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// „Footprint view”: jeden przełącznik, który przybliża wykres tak, by komórki footprintu pokazywały liczby (kotwica: świeca pod kursorem, a bez kursora
/// ostatnia widoczna), i drugim kliknięciem wraca do dokładnie zapamiętanego widoku. W replayu przybliżony widok podąża za bieżącą świecą.
/// Matematyka: <see cref="ClusterView"/> (Core, testowana).
/// </summary>
public sealed partial class CandleChart
{
    private const double ClusterAnimMs = 150;

    private ChartViewState? _cvSaved;
    private (double Right, double BarW, double Lo, double Hi) _animFrom, _animTo;
    private bool _animToAuto, _animActive;
    private long _animStart;

    /// <summary>Włączone przybliżenie Footprint view (jest zapamiętany widok do powrotu).</summary>
    public bool ClusterViewActive => _cvSaved is not null;
    internal event Action? ClusterViewChanged;

    /// <summary>Przełącza Footprint view; <paramref name="animate"/> = false ustawia widok od razu (zrzuty, testy). Zwraca true, gdy po wywołaniu widok jest przybliżony.</summary>
    public bool ToggleClusterView(bool animate = true)
    {
        if (_cvSaved is { } saved) { ExitClusterView(saved, animate); return false; }
        return EnterClusterView(animate);
    }

    private bool EnterClusterView(bool animate)
    {
        if (_n == 0 || _feed is null || _fps is not { Enabled: true } s || _inst is null || ActualWidth < 100 || ActualHeight < 100) return false;
        if (_resetPending) ApplyDefaultView();
        StopAnimKeepState();
        var (first, last) = Visible();
        if (last < first) return false;
        var (l0, h0) = PriceRange(first, last);

        // kotwica: świeca pod kursorem; bez kursora (przycisk) — ostatnia widoczna, w replayu to bieżąca
        var m = _mouse ?? (_fixedFraction is { } f ? new Point(f.X * PlotW, f.Y * PriceH) : (Point?)null);
        var hasCursor = m is { } q && q.X >= 0 && q.X <= PlotW && q.Y >= 0 && q.Y <= PlotH;
        var idx = hasCursor ? Math.Clamp(IndexAtX(m!.Value.X), 0, _n - 1) : last;
        var isLast = !hasCursor || idx >= _n - 1;

        var saved = new ChartViewState(_right, _barW, _auto, _lo, _hi, _followSpan, _n);

        var both = s.LeftOn && s.RightOn;
        var maxChars = AnchorChars(s, idx);
        var barW = ClusterView.RequiredBarW(ClusterView.TargetCellH, maxChars, s.BarPlacement, both, Math.Min(MaxSlot, PlotW));
        ref readonly var k = ref _c[idx];
        var span = ClusterView.PriceSpan(_inst.TickSize, s.CustomStep, PriceH, k.High - k.Low);
        var x = ClusterView.AnchorX(XCenter(idx), PlotW, barW, isLast);
        var right = ChartMath.ClampRight(ClusterView.RightFor(idx, x, PlotW, barW), _n, PlotW, barW);
        var (lo, hi) = ClusterView.Center(k.Low, k.High, span);

        _cvSaved = saved;
        _followSpan = 0;
        StartMove(animate, (right, barW, lo, hi), false, (l0, h0));
        ClusterViewChanged?.Invoke();
        return true;
    }

    private void ExitClusterView(ChartViewState saved, bool animate)
    {
        _cvSaved = null;
        var target = saved.Restored(_n);
        var right = ChartMath.ClampRight(target.Right, _n, PlotW, target.BarW);
        var (lo, hi) = target.Auto ? AutoRangeAt(right, target.BarW, target.FollowSpan) : (target.Lo, target.Hi);
        var cur = _auto ? PriceRangeNow() : (_lo, _hi);
        _followSpan = target.FollowSpan;
        StartMove(animate, (right, target.BarW, lo, hi), target.Auto, cur);
        ClusterViewChanged?.Invoke();
    }

    /// <summary>Znaków w liczbach komórki świecy-kotwicy (+1 zapasu na sąsiednie, większe świece); gdy ticki jeszcze się nie wczytały — 4.</summary>
    private int AnchorChars(FootprintSettings s, int idx)
    {
        try
        {
            var bars = _feed!.Get(_c, _n, idx, idx, _iv, _mode, s.CustomStep, _engine, out _, Vt);
            if (bars.Length > 0 && bars[0] is { } b)
            {
                var chars = IsBidAsk(s) ? 2 * Digits(FieldMax(b, FpField.BidAsk)) + 3
                    : Math.Max(s.LeftOn ? Digits(FieldMax(b, s.Left)) + (s.Left is FpField.Delta or FpField.DeltaPercent ? 1 : 0) : 0,
                               s.RightOn ? Digits(FieldMax(b, s.Right)) + (s.Right is FpField.Delta or FpField.DeltaPercent ? 1 : 0) : 0);
                return Math.Clamp(chars + 1, 3, 12);
            }
        }
        catch { /* brak ticków: wartość domyślna */ }
        return 4;
    }

    private (double Lo, double Hi) PriceRangeNow() { var (a, b) = Visible(); return b < a ? (0, 1) : PriceRange(a, b); }

    private (double Lo, double Hi) AutoRangeAt(double right, double barW, double followSpan)
    {
        var (r0, w0, a0, f0) = (_right, _barW, _auto, _followSpan);
        _right = right; _barW = barW; _auto = true; _followSpan = followSpan;
        var res = PriceRangeNow();
        _right = r0; _barW = w0; _auto = a0; _followSpan = f0;
        return res;
    }

    private void StartMove(bool animate, (double Right, double BarW, double Lo, double Hi) to, bool toAuto, (double Lo, double Hi) fromRange)
    {
        if (!animate)
        {
            _right = to.Right; _barW = to.BarW; _auto = toAuto; _lo = to.Lo; _hi = to.Hi;
            InvalidateBase();
            return;
        }
        _animFrom = (_right, _barW, fromRange.Lo, fromRange.Hi);
        _animTo = to; _animToAuto = toAuto; _animStart = Stopwatch.GetTimestamp(); _animActive = true;
        _auto = false; _lo = fromRange.Lo; _hi = fromRange.Hi;
        InvalidateBase();
    }

    /// <summary>Jeden krok animacji (~150 ms): wołane z OnRender przed liczeniem geometrii.</summary>
    private void StepAnim()
    {
        if (!_animActive) return;
        var t = Math.Min(1, Stopwatch.GetElapsedTime(_animStart).TotalMilliseconds / ClusterAnimMs);
        var e = t * t * (3 - 2 * t);
        double L(double a, double b) => a + (b - a) * e;
        _right = L(_animFrom.Right, _animTo.Right); _barW = L(_animFrom.BarW, _animTo.BarW);
        _lo = L(_animFrom.Lo, _animTo.Lo); _hi = L(_animFrom.Hi, _animTo.Hi); _auto = false;
        if (t >= 1) { _animActive = false; _auto = _animToAuto; }
        else Dispatcher.BeginInvoke(new Action(InvalidateBase), System.Windows.Threading.DispatcherPriority.Render);
    }

    /// <summary>Przerwanie animacji ręcznym ruchem (kółko, przeciąganie): zostaje bieżący stan pośredni.</summary>
    private void StopAnimKeepState() { if (_animActive) { _animActive = false; _auto = false; } }

    /// <summary>Wywoływane po zmianie danych (replay): przybliżony widok jedzie za bieżącą (ostatnią) świecą.</summary>
    private void ClusterFollow(int oldN)
    {
        if (_cvSaved is null || _engine is null || _n == 0 || _animActive) return;
        var lastIdx = _n - 1;
        var prevLast = Math.Max(oldN - 1, 0);
        var xPrev = XCenter(prevLast);
        if (xPrev < -_barW / 2 || xPrev > PlotW + _barW / 2) return;   // użytkownik odjechał od ostatniej świecy — nie ciągniemy go z powrotem
        var over = XCenter(lastIdx) + _barW / 2 - (PlotW - 2);
        if (over > 0) _right += over / _barW;
        if (!_auto)
        {
            ref readonly var k = ref _c[lastIdx];
            if (ClusterView.NeedsRecenter(k.Low, k.High, _lo, _hi))
                (_lo, _hi) = ClusterView.Center(k.Low, k.High, _hi - _lo);
        }
    }
}
