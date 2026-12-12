using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Tpo;

namespace VdReplay.App.Views;

/// <summary>
/// TPO Chart — mysz i warstwa kursora: najechana litera i ramka profilu, klik = zaznaczenie, przyciski „Split” i „POC ray” nad zaznaczonym profilem,
/// menu profilu (Merge / Divide / Undo / Reset / stany / POC Ray / All profiles), menu kolumn tabeli statystyk. Bez dwukliku: menu i okienka na puszczeniu przycisku.
/// Przeciąganie pola = przesuw (poziomo i w pionie), przeciąganie osi ceny = skala ceny, kółko = szerokość komórki.
/// </summary>
public sealed partial class TpoChartView
{
    private Point? _mouse;
    private Point _press;
    private bool _down, _moved;
    private enum Drag { None, Pan, ScaleY, Step }
    private Drag _drag;
    private double _pressScroll, _pressLo, _pressHi;
    private long _selFrom = long.MinValue;
    private Rect _btnSplit = Rect.Empty, _btnRay = Rect.Empty;
    private int _hoverStat = -1;

    /// <summary>Zrzuty (--snapshots): menu nie otwierają się na ekranie, ostatnie zostaje w <see cref="LastMenu"/>.</summary>
    internal static bool NoPopups { get; set; }
    internal List<object>? LastMenu { get; private set; }
    internal string LastMenuKind { get; private set; } = "";
    internal Rect SplitButtonRect => _btnSplit;
    internal Rect PocRayButtonRect => _btnRay;
    internal int SelectedIndex => _slots.FindIndex(s => s.P.From == _selFrom);
    internal IReadOnlyList<Slot> Slots => _slots;
    internal double PlotWidth => _pw;
    internal double PlotHeight => _ph;
    internal double CellHeight => _cellH;

    // ───────────────────────── trafienia ─────────────────────────
    private Rect Frame(Slot sl) =>
        new(new Point(sl.X0 - 2, Math.Floor(YOf(sl.P.Price(sl.P.MaxLvl) + sl.P.Inc / 2)) - 1), new Point(sl.X1 + 2, Math.Ceiling(YOf(sl.P.Price(sl.P.MinLvl) - sl.P.Inc / 2)) + 1));

    /// <summary>Profil pod punktem pola wykresu (w poziomie prostokąt profilu, w pionie zakres jego wierszy z marginesem 1 wiersza); -1 = żaden.</summary>
    internal int ProfileAt(Point m)
    {
        if (!_frOk || m.X < 0 || m.X > _pw || m.Y < 0 || m.Y > _ph) return -1;
        foreach (var sl in _slots)
        {
            if (m.X < sl.X0 || m.X > sl.X1) continue;
            var f = Frame(sl); f.Inflate(0, _cellH);
            return f.Contains(m) ? sl.Index : -1;
        }
        return -1;
    }

    /// <summary>Litera pod punktem: (poziom, litera) albo null.</summary>
    internal (int Lvl, TpoLetter L)? LetterAt(Point m)
    {
        var i = ProfileAt(m);
        if (i < 0) return null;
        var sl = _slots[i]; var p = sl.P;
        if (p.Overloaded) return null;
        var lvl = TpoProfile.Level(PriceAt(m.Y), p.Inc);
        var row = p.Row(lvl);
        if (row is null || row.Count == 0) return null;
        var col = (int)Math.Floor((m.X - sl.LettersX) / CellW);
        if (col < 0) return null;
        for (var j = 0; j < row.Count; j++) if (Columns(p, j, row[j].Bar).Contains(col)) return (lvl, row[j]);
        return null;
    }

    /// <summary>Świeca profilu pod kursorem: litery — jej świeca; poza literą — liniowo wzdłuż prostokąta profilu (konwerter osi X, §7.1.10).</summary>
    internal int BarAt(int profile, Point m)
    {
        var sl = _slots[profile]; var p = sl.P;
        if (LetterAt(m) is { } hit) return hit.L.Bar;
        var f = Math.Clamp((m.X - sl.X0) / Math.Max(1, sl.X1 - sl.X0), 0, 0.9999);
        return Math.Clamp((int)(f * p.Bars), 0, Math.Max(0, p.Bars - 1));
    }

    /// <summary>Czas pod kursorem (konwerter X → czas): w obrębie profilu liniowo po jego świecach; między profilami — początek następnego.</summary>
    internal long? TimeAt(double x)
    {
        if (!_frOk || _slots.Count == 0) return null;
        foreach (var sl in _slots)
        {
            if (x > sl.X1 + Gap) continue;
            if (x < sl.X0 || sl.P.BarTimes.Length == 0) return sl.P.BarTimes.Length > 0 ? sl.P.BarTimes[0] : null;
            var i = BarAt(sl.Index, new Point(x, -1e9));
            return sl.P.BarTimes[i];
        }
        var last = _slots[^1].P;
        return last.BarTimes.Length > 0 ? last.BarTimes[^1] : null;
    }

    private int StatRowAt(Point m) => StatsH > 0 && m.Y >= _statsY && m.Y < _statsY + S.StatColumns.Count * StatRowH ? (int)((m.Y - _statsY) / StatRowH) : -1;

    // ───────────────────────── warstwa kursora ─────────────────────────
    private void UpdateOverlay()
    {
        using var dc = _ov.RenderOpen();
        _btnSplit = _btnRay = Rect.Empty;
        if (!_frOk) return;
        var m = _mouse;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, _pw, _ph)));
        var hov = m is { } q && !_down ? ProfileAt(q) : -1;
        var sel = SelectedIndex;
        if (hov >= 0 && hov != sel) dc.DrawRectangle(null, _framePen, Frame(_slots[hov]));
        if (m is { } mm && LetterAt(mm) is { } hit && hov >= 0)
        {
            var sl = _slots[hov];
            var top = YOf(sl.P.Price(hit.Lvl) + sl.P.Inc / 2);
            var row = sl.P.Row(hit.Lvl)!;
            var j = row.FindIndex(x => x.Bar == hit.L.Bar);
            foreach (var col in Columns(sl.P, j, hit.L.Bar))
                dc.DrawRectangle(_hoverBack, null, new Rect(Math.Round(sl.X0) + (sl.LettersX - sl.X0) + col * CellW, top, CellW, _cellH));
        }
        if (sel >= 0)
        {
            var sl = _slots[sel];
            var f = Frame(sl);
            dc.DrawRectangle(null, _selPen, f);
            // przyciski „Split” i „POC ray” w prawym górnym rogu zaznaczonego profilu
            var a = Txt("Split", 11, _text); var b = Txt("POC ray", 11, sl.P.PocRay ? _accent : _text);
            double bh = 18, wa = a.Width + 14, wb = b.Width + 14;
            var y = f.Top - bh - 3; if (y < 2) y = f.Top + 3;
            var xr = Math.Min(f.Right, _pw - 4);
            _btnRay = new Rect(xr - wb, y, wb, bh); _btnSplit = new Rect(xr - wb - 4 - wa, y, wa, bh);
            foreach (var (r, t) in new[] { (_btnSplit, a), (_btnRay, b) })
            {
                var hot = m is { } p0 && r.Contains(p0);
                dc.DrawRoundedRectangle(hot ? Res("HoverBrush") : Res("ControlBrush"), _linePen, r, 4, 4);
                dc.DrawText(t, new Point(r.X + 7, r.Y + (bh - t.Height) / 2));
            }
        }
        // krzyż
        if (m is { } c && c.X >= 0 && c.X <= _pw && c.Y >= 0 && c.Y <= _ph && !_down)
        {
            var cx = Math.Floor(c.X) + 0.5; var cy = Math.Floor(c.Y) + 0.5;
            dc.DrawLine(_crossPen, new Point(0, cy), new Point(_pw, cy));
            dc.DrawLine(_crossPen, new Point(cx, 0), new Point(cx, _ph));
        }
        dc.Pop();
        if (m is { } c2 && c2.X >= 0 && c2.X <= _pw && c2.Y >= 0 && c2.Y <= _ph && !_down)
        {
            var price = PriceAt(c2.Y);
            var ft = Txt(Fmt(Math.Round(price / Inc) * Inc), 11, _text, bold: true);
            var r = new Rect(_pw + 2, Math.Round(c2.Y - 9), AxisW - 4, 18);
            dc.DrawRoundedRectangle(Res("ControlBrush"), _linePen, r, 3, 3);
            dc.DrawText(ft, new Point(_pw + 8, r.Top + (18 - ft.Height) / 2));
            var hl = LetterAt(c2) is { } lh && ProfileAt(c2) is var pi && pi >= 0 ? _slots[pi].P.BarTimes[lh.L.Bar] : (long?)null;
            if ((hl ?? TimeAt(c2.X)) is { } t)
            {
                var tt = Txt(VdReplay.Core.Replay.BlindDates.Format(MarketTime.ToDisplay(t), "ddd dd.MM HH:mm"), 11, _text, bold: true);
                var tr = new Rect(Math.Clamp(c2.X - tt.Width / 2 - 6, 0, Math.Max(0, _pw - tt.Width - 12)), _ph + 2, tt.Width + 12, TimeH - 4);
                dc.DrawRoundedRectangle(Res("ControlBrush"), _linePen, tr, 3, 3);
                dc.DrawText(tt, new Point(tr.X + 6, tr.Y + (tr.Height - tt.Height) / 2));
            }
            Legend(dc, c2);
        }
        if (_hoverStat >= 0 && StatsH > 0)
            dc.DrawRectangle(DimOf(_text, 0.06), null, new Rect(0, _statsY + _hoverStat * StatRowH, _pw, StatRowH));
        if (_stepMsg.Length > 0)
        {
            var ft = Txt(_stepMsg, 13, _text, bold: true);
            var r = new Rect(_pw / 2 - ft.Width / 2 - 12, 40, ft.Width + 24, ft.Height + 10);
            dc.DrawRoundedRectangle(Res("ControlBrush"), _linePen, r, 6, 6);
            dc.DrawText(ft, new Point(r.X + 12, r.Y + 5));
        }
    }

    /// <summary>Linijka informacji w lewym górnym rogu: profil, litera pod kursorem (świeca, czas), cena wiersza, liczba liter.</summary>
    private void Legend(DrawingContext dc, Point m)
    {
        var i = ProfileAt(m);
        if (i < 0) return;
        var p = _slots[i].P;
        var clock = new TpoClock(S, _vm.Mode, _vm.Instrument);
        var parts = new List<string> { ProfileLabel(p, clock) };
        if (LetterAt(m) is { } hit)
        {
            parts.Add($"{hit.L.Char}  {MarketTime.ToDisplay(p.BarTimes[hit.L.Bar]):HH:mm}");
            parts.Add(Fmt(p.Price(hit.Lvl)));
            parts.Add($"{p.RowCount(hit.Lvl)} TPO");
        }
        parts.Add($"POC {Fmt(p.Poc)}");
        if (p.HasVa) parts.Add($"VA {Fmt(p.Val)} – {Fmt(p.Vah)}");
        var ft = Txt(string.Join("   ", parts), 11.5, _soft);
        var r = new Rect(8, 6, ft.Width + 14, ft.Height + 6);
        dc.DrawRoundedRectangle(DimOf(_panel, 0.92), null, r, 4, 4);
        dc.DrawText(ft, new Point(15, 9));
    }

    // ───────────────────────── tabela statystyk ─────────────────────────
    internal static string StatName(TpoStat s) => s switch
    {
        TpoStat.Tpo => "TPO", TpoStat.Vah => "VAH", TpoStat.Val => "VAL", TpoStat.Poc => "POC", TpoStat.Rf => "RF", TpoStat.Midpoint => "Midpoint",
        TpoStat.Volume => "Volume", TpoStat.Delta => "Delta", TpoStat.Trades => "Trades", TpoStat.TpoUp => "TPO Up", TpoStat.TpoDown => "TPO Down",
        TpoStat.PocCount => "POC Count", TpoStat.VaVolume => "VA Volume", TpoStat.Range => "Range", TpoStat.RangeTicks => "Range (ticks)",
        TpoStat.VaRange => "VA range", TpoStat.VaRangeTicks => "VA range (ticks)", TpoStat.IbHigh => "IB High", TpoStat.IbLow => "IB Low",
        TpoStat.IbRange => "IB range", TpoStat.IbRangeTicks => "IB range (ticks)", TpoStat.IbVolume => "IB Volume", _ => s.ToString(),
    };

    /// <summary>Kolumny tabeli (Volume, Delta, Trades, VA Volume z danych order flow profilu; bez nich Volume = suma wolumenu świec).</summary>
    internal static readonly TpoStat[] Available = Enum.GetValues<TpoStat>();

    /// <summary>Wartość komórki tabeli (null = pusta) i tekst.</summary>
    internal (double? V, string T) Stat(TpoStat st, TpoProfile p)
    {
        if (p.Overloaded) return (null, "");
        var tick = p.Tick;
        var flow = st is TpoStat.Volume or TpoStat.Delta or TpoStat.Trades or TpoStat.VaVolume ? FlowOf(p) : null;
        var fl = flow is { Loaded: true };
        string N(double v) => v.ToString("N0", Inv).Replace(',', ' ');
        (double?, string) Px(double v, bool ok = true) => ok && !double.IsNaN(v) ? (v, Fmt(v)) : (null, "");
        (double?, string) Q(double v, bool ok = true) => ok && !double.IsNaN(v) ? (v, N(v)) : (null, "");
        return st switch
        {
            TpoStat.Tpo => Q(p.Tpo),
            TpoStat.Vah => Px(p.Vah, p.HasVa),
            TpoStat.Val => Px(p.Val, p.HasVa),
            TpoStat.Poc => Px(p.Poc),
            TpoStat.Rf => (p.Rf, p.Rf.ToString("+0;-0;0", Inv)),
            TpoStat.Midpoint => Px(p.Mid),
            TpoStat.Volume => Q(fl ? flow!.Volume : p.Volume),
            TpoStat.Delta => fl ? (flow!.Delta, flow.Delta.ToString("+#,0;-#,0;0", Inv).Replace(',', ' ')) : (null, ""),
            TpoStat.Trades => Q(fl ? flow!.Trades : double.NaN),
            TpoStat.VaVolume => Q(fl && flow!.HasVa ? flow.VaVolume : double.NaN),
            TpoStat.TpoUp => Q(p.TpoUp),
            TpoStat.TpoDown => Q(p.TpoDown),
            TpoStat.PocCount => Q(p.PocCount),
            TpoStat.Range => Px(p.Range),
            TpoStat.RangeTicks => Q(Math.Round(p.Range / tick)),
            TpoStat.VaRange => Px(p.VaRange, p.HasVa),
            TpoStat.VaRangeTicks => Q(Math.Round(p.VaRange / tick), p.HasVa),
            TpoStat.IbHigh => Px(p.IbHigh, p.HasIb),
            TpoStat.IbLow => Px(p.IbLow, p.HasIb),
            TpoStat.IbRange => Px(p.IbRange, p.HasIb),
            TpoStat.IbRangeTicks => Q(Math.Round(p.IbRange / tick), p.HasIb),
            TpoStat.IbVolume => Q(p.IbVolume, p.HasIb),
            _ => (null, ""),
        };
    }

    private Brush StatBase(TpoStat st, double v) => st switch
    {
        TpoStat.Volume or TpoStat.VaVolume or TpoStat.IbVolume => _accent,
        TpoStat.Trades => Res("VaPick06Brush"),
        TpoStat.Delta or TpoStat.Rf => v >= 0 ? Res("ImbBuyBrush") : Res("ImbSellBrush"),
        _ => _soft,
    };

    /// <summary>Tabela pod profilami (§7.1.8): kolumna nazw po lewej, wartości wycentrowane pod profilami, tło „heat” wg min–max wiersza (RF/Delta osobno dla + i −).</summary>
    private void DrawStats(DrawingContext dc, double w)
    {
        var cols = S.StatColumns;
        _statsY = _ph + TimeH;
        var y0 = _statsY;
        dc.DrawRectangle(_panel, null, new Rect(0, y0, w, StatsH));
        _headW = cols.Max(c => Txt(StatName(c), 11, _muted).Width) + 14;
        var vis = _slots.Where(s => s.X1 > _headW && s.X0 < _pw).ToList();
        dc.PushClip(new RectangleGeometry(new Rect(0, y0, _pw, StatsH)));
        for (var r = 0; r < cols.Count; r++)
        {
            var y = y0 + r * StatRowH; var st = cols[r];
            var vals = vis.Select(s => Stat(st, s.P)).ToList();
            var signed = st is TpoStat.Rf or TpoStat.Delta;
            var pos = vals.Where(v => v.V is > 0 || (!signed && v.V.HasValue)).Select(v => v.V!.Value).ToList();
            var neg = vals.Where(v => signed && v.V is < 0).Select(v => -v.V!.Value).ToList();
            for (var i = 0; i < vis.Count; i++)
            {
                var sl = vis[i]; var (v, t) = vals[i];
                var x0 = Math.Max(_headW, sl.X0); var x1 = Math.Min(_pw, sl.X1);
                if (x1 - x0 < 4) continue;
                if (v is { } val)
                {
                    var set = signed && val < 0 ? neg : pos; var a = Math.Abs(val);
                    if (set.Count > 1 && set.Max() > set.Min() + 1e-12)
                    {
                        var f = (a - set.Min()) / (set.Max() - set.Min());
                        var strong = st is TpoStat.Volume or TpoStat.IbVolume or TpoStat.VaVolume or TpoStat.Trades or TpoStat.Delta or TpoStat.Rf;
                        dc.DrawRectangle(DimOf(StatBase(st, val), Math.Round(strong ? 0.06 + 0.3 * f : 0.03 + 0.14 * f, 2)), null, new Rect(x0, y + 1, x1 - x0, StatRowH - 1));
                    }
                }
                if (t.Length == 0) continue;
                var ft = Txt(t, 11, _text);
                if (ft.Width > sl.X1 - sl.X0 - 2) ft = Txt("…", 11, _text);
                var cx = (sl.X0 + sl.X1) / 2 - ft.Width / 2;
                if (cx < _headW + 2) continue;
                dc.DrawText(ft, new Point(cx, y + (StatRowH - ft.Height) / 2));
            }
            dc.DrawLine(_gridPen, new Point(0, Math.Floor(y + StatRowH) + 0.5), new Point(_pw, Math.Floor(y + StatRowH) + 0.5));
        }
        dc.Pop();
        dc.DrawRectangle(_panel, null, new Rect(0, y0, _headW, StatsH));
        dc.DrawLine(_linePen, new Point(_headW - 0.5, y0), new Point(_headW - 0.5, y0 + StatsH));
        for (var r = 0; r < cols.Count; r++)
        {
            var ft = Txt(StatName(cols[r]), 11, _muted);
            dc.DrawText(ft, new Point(7, y0 + r * StatRowH + (StatRowH - ft.Height) / 2));
        }
    }

    // ───────────────────────── mysz ─────────────────────────
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SimMove(e.GetPosition(this)); }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_down) return;
        _mouse = null; _hoverStat = -1;
        UpdateOverlay();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        SimDown(e.GetPosition(this), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
        SimUp(e.GetPosition(this), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        SimRightUp(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Zoom(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    /// <summary>Kółko: następny/poprzedni „główny” poziom zoomu X (szerokość komórki); przesuw skalowany tak, by prawa krawędź została na miejscu.</summary>
    internal void Zoom(int dir)
    {
        var lv = TpoSettings.WheelLevels; var cur = CellW;
        var next = dir > 0 ? lv.FirstOrDefault(v => v > cur, cur) : lv.LastOrDefault(v => v < cur, cur);
        if (next == cur) return;
        _scroll *= (double)next / cur;
        S.CellWidth = next;
        _vm.TpoLayoutChanged();
        InvalidateVisual();
    }

    internal void SimMove(Point p)
    {
        _mouse = p;
        if (_down)
        {
            if (!_moved && (Math.Abs(p.X - _press.X) > 3 || Math.Abs(p.Y - _press.Y) > 3)) _moved = true;
            if (_moved && _drag == Drag.Pan)
            {
                _scroll = _pressScroll + (p.X - _press.X);
                var dy = (p.Y - _press.Y) / _k;
                if (Math.Abs(p.Y - _press.Y) > 3 || !_autoY) { _autoY = false; _lo = _pressLo + dy; _hi = _pressHi + dy; }
                InvalidateVisual();
                return;
            }
            if (_moved && _drag == Drag.Step) { StepDragMove(p); return; }
            if (_moved && _drag == Drag.ScaleY)
            {
                if (S.FixedRatio) { var dy = (p.Y - _press.Y) / _k; _autoY = false; _lo = _pressLo + dy; _hi = _pressHi + dy; InvalidateVisual(); return; }
                var f = Math.Exp((p.Y - _press.Y) / 150.0);
                var mid = (_pressLo + _pressHi) / 2; var half = (_pressHi - _pressLo) / 2 * f;
                _autoY = false; _lo = mid - half; _hi = mid + half;
                InvalidateVisual();
                return;
            }
        }
        _hoverStat = StatRowAt(p);
        UpdateOverlay();
    }

    /// <summary>Wciśnięcie lewego przycisku: pole = przesuw; skala cen = skalowanie (kwadraciki rosną/maleją, krok bez zmian); Ctrl na skali = zmiana kroku (bez Fixed ratio).</summary>
    internal void SimDown(Point p, bool ctrl = false)
    {
        _down = true; _moved = false; _press = p; _mouse = p;
        _pressScroll = _scroll; _pressLo = _lo; _pressHi = _hi; _stepStart = _b.Step;
        _drag = !_frOk ? Drag.None
            : p.X > _pw && p.Y < _ph ? (ctrl && !S.FixedRatio ? Drag.Step : Drag.ScaleY)
            : p.X <= _pw && p.Y <= _ph && !_btnSplit.Contains(p) && !_btnRay.Contains(p) ? Drag.Pan : Drag.None;
        UpdateOverlay();
    }

    /// <summary>Puszczenie lewego przycisku: bez przesunięcia = klik (przycisk nad profilem albo zaznaczenie profilu).</summary>
    internal void SimUp(Point p, bool ctrl = false)
    {
        var click = _down && !_moved;
        if (_drag == Drag.Step && _moved) _vm.TpoLayoutChanged();   // zapis nowego kroku
        _down = false; _drag = Drag.None;
        if (click) Click(p, ctrl);
        UpdateOverlay();
    }

    private void Click(Point p, bool ctrl)
    {
        var sel = SelectedIndex;
        if (sel >= 0 && _btnSplit.Contains(p)) { ShowMenu(StateMenu(sel, ctrl), "split", p); return; }
        if (sel >= 0 && _btnRay.Contains(p))
        {
            if (ctrl) { var on = _b.Profiles.Any(x => !x.PocRay); _b.SetPocRay(-1, on, _vm.TpoLayout, S, _vm.Mode); }
            else _b.SetPocRay(sel, !_b.Profiles[sel].PocRay, _vm.TpoLayout, S, _vm.Mode);
            LayoutChanged();
            return;
        }
        var i = ProfileAt(p);
        _selFrom = i >= 0 ? _b.Profiles[i].From : long.MinValue;
    }

    /// <summary>Zaznacza profil (zrzuty, testy); -1 = odznacz.</summary>
    internal void Select(int i) { _selFrom = i >= 0 && i < _b.Profiles.Count ? _b.Profiles[i].From : long.MinValue; UpdateOverlay(); }

    internal void SimRightUp(Point p)
    {
        if (!_frOk) return;
        if (StatRowAt(p) >= 0 || (p.Y > _ph + TimeH && p.X < _pw)) { ShowMenu(StatsMenu(), "stats", p); return; }
        if (p.X > _pw) { ShowMenu([Item("Auto fit price scale", () => { _autoY = true; InvalidateVisual(); }, check: _autoY)], "axis", p); return; }
        var i = ProfileAt(p);
        if (i < 0) return;
        ShowMenu(ProfileMenu(i, BarAt(i, p)), "profile", p);
    }

    // ───────────────────────── menu ─────────────────────────
    private static readonly (TpoState S, string T)[] States = [(TpoState.Standard, "Standard"), (TpoState.Split, "Split"), (TpoState.StandardAndSplit, "Standard & Split"), (TpoState.SplitAndStandard, "Split & Standard")];

    private MenuItem Item(string text, Action click, bool enabled = true, bool check = false, bool submenu = false)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = VdReplay.App.Theme.Icon.Of("IconCheck", 14, _accent);
        mark.Margin = new Thickness(0, 0, 4, 0); mark.Visibility = check ? Visibility.Visible : Visibility.Hidden;
        head.Children.Add(mark);
        head.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        if (submenu) head.Children.Add(new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconChevronRight"), Width = 13, Height = 13, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var mi = new MenuItem { Header = head, IsEnabled = enabled };
        if (check) mi.Foreground = _accent;
        mi.Click += (_, _) => click();
        return mi;
    }

    /// <summary>Menu przycisku „Split”: 4 stany (Ctrl = wszystkie profile).</summary>
    private List<object> StateMenu(int i, bool all)
    {
        var cur = _b.Profiles[i].State;
        return [.. States.Select(x => (object)Item(x.T, () => { _b.SetState(all ? -1 : i, x.S, _vm.TpoLayout, S, _vm.Mode); LayoutChanged(); }, check: x.S == cur))];
    }

    /// <summary>Menu profilu (§7.1.11): Merge left/right, Divide at bar (+continuous), Undo last merge, Reset all, 4 stany, POC Ray, All profiles strzałka.</summary>
    internal List<object> ProfileMenu(int i, int bar)
    {
        var p = _b.Profiles[i]; var L = _vm.TpoLayout; var s = S; var mode = _vm.Mode;
        void Do(Func<bool> act) { if (act()) LayoutChanged(); }
        var list = new List<object>
        {
            Item("Merge left", () => Do(() => _b.Merge(i, false, L, s, mode)), _b.AllowMerge(i, false) >= 0),
            Item("Merge right", () => Do(() => _b.Merge(i, true, L, s, mode)), _b.AllowMerge(i, true) >= 0),
            Item("Divide at bar", () => Do(() => _b.Divide(i, bar, false, L, s, mode)), _b.AllowDivide(i, bar)),
            Item("Divide at bar continuous", () => Do(() => _b.Divide(i, bar, true, L, s, mode)), _b.AllowDivide(i, bar)),
            Item("Undo last merge", () => Do(() => _b.Undo(i, L, s, mode)), _b.AllowUndo(i)),
            Item("Reset all", () => { TpoBuilder.Reset(L); LayoutChanged(); }, L.Modified),
            new Separator(),
        };
        list.AddRange(States.Select(x => (object)Item(x.T, () => { _b.SetState(i, x.S, L, s, mode); LayoutChanged(); }, check: p.State == x.S)));
        list.Add(new Separator());
        list.Add(Item("POC Ray", () => { _b.SetPocRay(i, !p.PocRay, L, s, mode); LayoutChanged(); }, check: p.PocRay));
        var all = Item("All profiles", () => { }, submenu: true);
        all.Click += (_, e) => { e.Handled = true; OpenAllProfiles(all); };
        all.StaysOpenOnClick = true;
        list.Add(all);
        return list;
    }

    /// <summary>Podmenu „All profiles”: 4 stany i POC Ray dla wszystkich profili (zaznaczone, gdy wszystkie mają ray).</summary>
    internal List<object> AllProfilesMenu()
    {
        var L = _vm.TpoLayout; var s = S; var mode = _vm.Mode;
        var list = States.Select(x => (object)Item(x.T, () => { _b.SetState(-1, x.S, L, s, mode); LayoutChanged(); }, check: _b.Profiles.All(p => p.State == x.S))).ToList();
        list.Add(new Separator());
        var allRay = _b.Profiles.All(p => p.PocRay);
        list.Add(Item("POC Ray", () => { _b.SetPocRay(-1, !allRay, L, s, mode); LayoutChanged(); }, check: allRay));
        return list;
    }

    private ContextMenu? _menu, _sub;

    private void OpenAllProfiles(MenuItem anchor)
    {
        if (NoPopups) { LastMenu = AllProfilesMenu(); LastMenuKind = "all"; return; }
        _sub = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Right };
        foreach (var o in AllProfilesMenu()) _sub.Items.Add(o);
        _sub.Closed += (_, _) => { if (_menu is { IsOpen: true }) _menu.IsOpen = false; };
        _sub.IsOpen = true;
    }

    /// <summary>Menu kolumn tabeli statystyk: włączanie/wyłączanie wierszy (kolejność = kolejność włączania).</summary>
    private List<object> StatsMenu()
    {
        var s = S;
        return [.. Available.Select(st => (object)Item(StatName(st), () =>
        {
            if (!s.StatColumns.Remove(st)) s.StatColumns.Add(st);
            _vm.TpoStyleChanged();
        }, check: s.StatColumns.Contains(st)))];
    }

    private void ShowMenu(List<object> items, string kind, Point at)
    {
        LastMenu = items; LastMenuKind = kind;
        if (NoPopups) return;
        _menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.RelativePoint, HorizontalOffset = at.X, VerticalOffset = at.Y };
        foreach (var o in items) _menu.Items.Add(o);
        _menu.IsOpen = true;
    }

    /// <summary>Karta menu do zrzutu (te same pozycje co ContextMenu, w powierzchni menu).</summary>
    internal static FrameworkElement MenuCard(List<object> items)
    {
        var p = new StackPanel();
        foreach (var o in items) if (o is UIElement u) p.Children.Add(u);
        return new Border { Style = (Style)Application.Current.FindResource("MenuSurface"), Child = p };
    }
}
