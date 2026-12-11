using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Tpo;

namespace VdReplay.App.Views;

/// <summary>
/// TPO Chart, część B: dane order flow profili (wolumen, delta z agresora, transakcje — <see cref="TpoFlow"/> z footprintu do T), kolorowanie Delta*/Volume*,
/// profil wolumenu obok liter, linie „Draw lines” (End of profile / Until intersection / Ray), zmiana kroku przeciąganiem skali cen („Custom step: N”), skróty TPO bez domyślnych klawiszy.
/// </summary>
public sealed partial class TpoChartView
{
    // ───────────────────────── dane order flow ─────────────────────────
    private readonly Dictionary<int, TpoFlow> _flows = [];
    private bool _feedWired;
    private FootprintFeed? _feed;

    /// <summary>Czy potrzebne są dane footprintu (§7.1.8 „zapotrzebowanie na dane Volume Analysis”).</summary>
    internal bool NeedFlow
    {
        get
        {
            var s = S;
            return s.VolumeProfile || s.Coloring >= TpoColoring.DeltaProfile
                || (s.ShowStats && s.StatColumns.Any(c => c is TpoStat.Delta or TpoStat.Trades or TpoStat.VaVolume))
                || s.VolumePocLine.Mode != TpoLines.None || s.VolumeVaLine.Mode != TpoLines.None;
        }
    }

    /// <summary>Dane profilu: zakończone z pamięci (klucz = wersja profilu), bieżący w replayu liczony co klatkę (minuta w budowie z ticków do T).</summary>
    internal TpoFlow? FlowOf(TpoProfile p)
    {
        if (_vm.Tpo is null || !NeedFlow || p.Overloaded || p.BarTimes.Length == 0) return null;
        var feed = _vm.TpoFeed;
        if (feed is null) return null;
        if (!ReferenceEquals(feed, _feed)) { _feed = feed; _flows.Clear(); _feedWired = false; }
        if (!_feedWired) { _feedWired = true; feed.Updated += () => Dispatcher.BeginInvoke(() => { _flows.Clear(); _profCache.Clear(); InvalidateVisual(); }); }
        var live = _vm.Engine is not null && ReferenceEquals(p, _b.Profiles[^1]);
        if (!live && _flows.TryGetValue(p.Version, out var hit)) return hit;
        var span = Math.Max(1, _vm.Interval.Minutes) * 60L;
        var range = feed.Range(p.BarTimes[0], p.BarTimes[^1] + span, _vm.Engine, out var pend1);
        var bars = feed.Get(_c, _n, p.First, p.Last, _vm.Interval, _vm.Mode, 1, _vm.Engine, out var pend2);
        var f = TpoFlow.Build(p, range, bars, S.VolumeField, S.ValueAreaPercent);
        if (pend1 || pend2) f.Loaded = false;
        if (!live && !pend1 && !pend2)
        {
            if (_flows.Count > 400) _flows.Clear();
            _flows[p.Version] = f;
        }
        return f;
    }

    /// <summary>Min/max sumy profilu wśród widocznych profili (kolorowanie DeltaProfile / VolumeProfile).</summary>
    private (double Min, double Max) ProfileRange()
    {
        var s = S;
        if (s.Coloring is not (TpoColoring.DeltaProfile or TpoColoring.VolumeProfile)) return (0, 0);
        double mn = double.MaxValue, mx = double.MinValue;
        foreach (var sl in _slots)
        {
            if (sl.X1 < 0 || sl.X0 > _pw || FlowOf(sl.P) is not { Loaded: true } f) continue;
            var v = s.Coloring == TpoColoring.DeltaProfile ? f.Delta : f.Volume;
            mn = Math.Min(mn, v); mx = Math.Max(mx, v);
        }
        return mn > mx ? (0, 0) : (mn, mx);
    }

    // ───────────────────────── profil wolumenu obok liter ─────────────────────────
    /// <summary>Szerokość strefy profilu wolumenu (po prawej stronie profilu): procent szerokości liter, co najmniej 24 px.</summary>
    private double VolumeZone(TpoProfile p) => S.VolumeProfile ? Math.Max(24, p.BaseWidth * CellW * S.VolumeWidthPercent / 100.0) + 6 : 0;

    private void DrawVolumeProfile(DrawingContext dc, TpoProfile p, TpoFlow? f, double x0, double w)
    {
        if (f is not { Loaded: true } || f.RowValue.Length == 0 || f.MaxAbs <= 0) return;
        var s = S; var ch = _cellH;
        var va = Hex(null, "VaBrush"); var poc = Hex(null, "PocBrush");
        var up = RoleBrush(TpoPaintRole.DeltaUp); var dn = RoleBrush(TpoPaintRole.DeltaDown);
        var delta = s.VolumeField == VaField.Delta;
        for (var r = 0; r < f.RowValue.Length; r++)
        {
            var v = f.RowValue[r]; if (v == 0) continue;
            var lvl = f.RowMin + r;
            var len = Math.Max(1, Math.Abs(v) / f.MaxAbs * (w - 6));
            var inVa = f.HasVa && lvl >= f.ValLvl && lvl <= f.VahLvl;
            Brush b = delta ? (v >= 0 ? up : dn) : va;
            b = lvl == f.PocLvl && !delta ? poc : DimOf(b, s.VolumeShowValueArea && !inVa ? 0.3 : 0.75);
            var top = RowTop(p, lvl);
            dc.DrawRectangle(b, null, new Rect(x0 + 3, top + (ch > 3 ? 0.5 : 0), len, Math.Max(1, ch - (ch > 3 ? 1 : 0))));
        }
    }

    // ───────────────────────── linie poziomów ─────────────────────────
    /// <summary>Linie „Draw lines” wszystkich widocznych profili (§7.1.10). Rysowane tylko, gdy cena mieści się w zakresie skali.</summary>
    private void DrawLines(DrawingContext dc)
    {
        var s = S;
        for (var i = 0; i < _slots.Count; i++)
        {
            var sl = _slots[i]; var p = sl.P;
            if (p.Overloaded || sl.X0 > _pw) continue;
            void L(TpoLineSettings ls, double price, string key, string? hex = null)
            {
                if (ls.Mode == TpoLines.None || double.IsNaN(price)) return;
                LevelLine(dc, i, price, ls, Hex(ls.Color ?? hex, key));
            }
            if (s.Poc != TpoPoc.None) L(s.PocLine, p.Poc, "PocBrush", s.PocFinalColor);
            if (s.ShowValueArea && p.HasVa) { L(s.VaLine, p.Vah, "VaBrush"); L(s.VaLine, p.Val, "VaBrush"); }
            foreach (var sg in p.Singles) L(s.SinglesLine, p.Price(sg), "TextSoftBrush");
            if (s.ShowMidpoint) L(s.MidpointLine, p.Mid, "VaPick09Brush", s.MidpointColor);
            if (s.ShowOpen) L(s.OpenLine, p.Open, "TextBrush", s.OpenColor);
            if (s.ShowClose) L(s.CloseLine, p.Close, "TextBrush", s.CloseColor);
            if (s.ShowIb && p.HasIb)
            {
                L(s.IbHighLine, p.IbHigh, "VaPick03Brush", s.IbColor); L(s.IbMidLine, p.IbMid, "VaPick03Brush", s.IbColor); L(s.IbLowLine, p.IbLow, "VaPick03Brush", s.IbColor);
                foreach (var e in s.IbExtensions)
                {
                    L(e.Line, p.IbHigh + p.IbRange * e.Value / 100.0, "VaPick03Brush", s.IbColor);
                    L(e.Line, p.IbLow - p.IbRange * e.Value / 100.0, "VaPick03Brush", s.IbColor);
                }
            }
            if (s.VolumeProfile && FlowOf(p) is { Loaded: true, HasVa: true } f)
            {
                L(s.VolumePocLine, p.Price(f.PocLvl), "PocBrush");
                L(s.VolumeVaLine, p.Price(f.VahLvl), "VaBrush"); L(s.VolumeVaLine, p.Price(f.ValLvl), "VaBrush");
            }
        }
    }

    /// <summary>
    /// Jedna linia poziomu profilu <paramref name="i"/>: od końca liter wiersza (Standard) albo prawej krawędzi profilu; End of profile — do początku następnego profilu,
    /// Until intersection — do lewej krawędzi pierwszego dalszego profilu, którego zakres cen obejmuje poziom, Ray — do prawej krawędzi pola.
    /// </summary>
    private void LevelLine(DrawingContext dc, int i, double price, TpoLineSettings ls, Brush b)
    {
        var y = YOf(price);
        if (y < 0 || y > _ph) return;
        var sl = _slots[i]; var p = sl.P;
        var lvl = TpoProfile.Level(price, p.Inc);
        var x0 = p.State == TpoState.Standard ? sl.LettersX + Math.Max(0, p.RowCount(lvl)) * CellW : sl.X1;
        double x1;
        switch (ls.Mode)
        {
            case TpoLines.EndOfProfile: x1 = i + 1 < _slots.Count ? _slots[i + 1].X0 : sl.X1 + RightPad / 2; break;
            case TpoLines.UntilIntersection:
                x1 = _pw;
                for (var j = i + 1; j < _slots.Count; j++)
                {
                    var q = _slots[j].P;
                    if (q.Overloaded) continue;
                    if (price >= q.Price(q.MinLvl) - q.Inc / 2 && price <= q.Price(q.MaxLvl) + q.Inc / 2) { x1 = _slots[j].X0; break; }
                }
                break;
            default: x1 = _pw; break;
        }
        if (x1 <= x0) return;
        var yy = Math.Floor(y) + (ls.Width % 2 == 1 ? 0.5 : 0);
        dc.DrawLine(LinePen(b, ls.Style, ls.Width), new Point(x0, yy), new Point(Math.Min(x1, _pw), yy));
    }

    private readonly Dictionary<(Brush, LineKind, int), Pen> _linePens = [];

    private Pen LinePen(Brush b, LineKind kind, int width)
    {
        if (_linePens.TryGetValue((b, kind, width), out var p)) return p;
        double[]? dash = kind switch { LineKind.Dash => [4.0, 3.0], LineKind.Dot => [1.0, 3.0], LineKind.DashDot => [4.0, 3.0, 1.0, 3.0], _ => null };
        return _linePens[(b, kind, width)] = MkPen(b, width, dash);
    }

    // ───────────────────────── krok przeciąganiem skali cen ─────────────────────────
    private int _stepStart;
    private string _stepMsg = "";
    private DispatcherTimer? _stepTimer;

    /// <summary>Przeciąganie skali cen (bez Fixed ratio, bez Ctrl): krok = <see cref="TpoBuilder.StepDrag"/>(krok startowy, round(Δy/10)); przeliczenie istniejących profili.</summary>
    private void StepDragMove(Point p)
    {
        var ticks = (int)Math.Round((p.Y - _press.Y) / 10.0);
        var step = TpoBuilder.StepDrag(_stepStart, ticks);
        if (step == S.CustomStep && S.UseCustomStep) return;
        S.UseCustomStep = true; S.CustomStep = step;
        ShowStepMessage(step);
        SettingsChanged(recalc: false);
        _b.Invalidate(); Rebuild(force: true);
    }

    private void ShowStepMessage(int step)
    {
        _stepMsg = $"Custom step: {step}";
        _stepTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => { _stepMsg = ""; _stepTimer!.Stop(); UpdateOverlay(); }, Dispatcher);
        _stepTimer.Stop(); _stepTimer.Start();
    }

    internal string StepMessage => _stepMsg;

    // ───────────────────────── skróty ─────────────────────────
    /// <summary>Polecenia grupy „TPO” (§7.1.11) — bez przypisanych domyślnie klawiszy; gest ustawia się w oknie ustawień (Hotkeys).</summary>
    internal static readonly (string Id, string Name)[] Commands =
    [
        ("poc", "Show POC"), ("va", "Show Value Area"), ("ib", "Show Initial Balance"), ("mid", "Show Midpoint"),
        ("all-std", "All profiles - Standard"), ("all-split", "All profiles - Split"), ("all-stdsplit", "All profiles - Standard & Split"), ("all-splitstd", "All profiles - Split & Standard"), ("all-ray", "All profiles - POC Ray"),
        ("sel-std", "Selected profile - Standard"), ("sel-split", "Selected profile - Split"), ("sel-stdsplit", "Selected profile - Standard & Split"), ("sel-ray", "Selected profile - POC Ray"),
        ("merge-r", "Merge right"), ("merge-l", "Merge left"), ("divide", "Divide at bar"), ("divide-c", "Divide at bar continuous"), ("undo", "Undo last merge"), ("reset", "Reset all"),
    ];

    /// <summary>Zapis gestu: „Ctrl+Shift+P”; null dla samego modyfikatora.</summary>
    internal static string? Gesture(Key key, ModifierKeys mods)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System or Key.None) return null;
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var g = Gesture(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        if (g is null || _vm.Tpo is null) return;
        var id = S.Hotkeys.FirstOrDefault(kv => string.Equals(kv.Value, g, StringComparison.OrdinalIgnoreCase)).Key;
        if (id is not null && RunCommand(id)) e.Handled = true;
    }

    /// <summary>Wykonuje polecenie TPO; „Selected profile” i układ dotyczą profilu pod kursorem (albo zaznaczonego). false = nic do zrobienia.</summary>
    internal bool RunCommand(string id)
    {
        var s = S; var L = _vm.TpoLayout; var mode = _vm.Mode;
        var at = _mouse is { } m ? ProfileAt(m) : -1;
        if (at < 0) at = SelectedIndex;
        bool Layout(Func<bool> act) { if (!act()) return false; LayoutChanged(); return true; }
        switch (id)
        {
            case "poc": s.Poc = s.Poc == TpoPoc.None ? TpoPoc.Final : TpoPoc.None; _vm.TpoStyleChanged(); return true;
            case "va": s.ShowValueArea = !s.ShowValueArea; _vm.TpoStyleChanged(); return true;
            case "ib": s.ShowIb = !s.ShowIb; _vm.TpoStyleChanged(); return true;
            case "mid": s.ShowMidpoint = !s.ShowMidpoint; _vm.TpoStyleChanged(); return true;
            case "all-std": _b.SetState(-1, TpoState.Standard, L, s, mode); LayoutChanged(); return true;
            case "all-split": _b.SetState(-1, TpoState.Split, L, s, mode); LayoutChanged(); return true;
            case "all-stdsplit": _b.SetState(-1, TpoState.StandardAndSplit, L, s, mode); LayoutChanged(); return true;
            case "all-splitstd": _b.SetState(-1, TpoState.SplitAndStandard, L, s, mode); LayoutChanged(); return true;
            case "all-ray": _b.SetPocRay(-1, _b.Profiles.Any(p => !p.PocRay), L, s, mode); LayoutChanged(); return true;
        }
        if (at < 0) return false;
        var bar = _mouse is { } mm ? BarAt(at, mm) : 0;
        return id switch
        {
            "sel-std" => Layout(() => { _b.SetState(at, TpoState.Standard, L, s, mode); return true; }),
            "sel-split" => Layout(() => { _b.SetState(at, TpoState.Split, L, s, mode); return true; }),
            "sel-stdsplit" => Layout(() => { _b.SetState(at, TpoState.StandardAndSplit, L, s, mode); return true; }),
            "sel-ray" => Layout(() => { _b.SetPocRay(at, !_b.Profiles[at].PocRay, L, s, mode); return true; }),
            "merge-r" => Layout(() => _b.Merge(at, true, L, s, mode)),
            "merge-l" => Layout(() => _b.Merge(at, false, L, s, mode)),
            "divide" => Layout(() => _b.Divide(at, bar, false, L, s, mode)),
            "divide-c" => Layout(() => _b.Divide(at, bar, true, L, s, mode)),
            "undo" => Layout(() => _b.Undo(at, L, s, mode)),
            "reset" => Layout(() => { if (!L.Modified) return false; TpoBuilder.Reset(L); return true; }),
            _ => false,
        };
    }
}
