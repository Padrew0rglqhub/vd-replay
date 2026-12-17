using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>Obiekty VA na wykresie, które użytkownik stawia i edytuje: Custom profile (dwa kliki = zakres; zaznaczenie, krawędzie, kosz/Delete, dwuklik = ustawienia).</summary>
public sealed partial class CandleChart
{
    private Action? _vaChanged, _drawDone;
    private string? _drawMode;
    private int _drawAnchor = -1;
    private int _selProfile, _dragEdge = -1;
    private readonly List<(int Id, Rect Box, Rect Trash)> _cpHit = [];

    /// <summary>Dwuklik w obiekt (Custom profile / Custom VWAP): (nazwa grupy ustawień, np. „Custom VWAP #2”, punkt w układzie wykresu) — okno ustawień obiektu otwiera karta wykresu.</summary>
    public event Action<string, Point>? ObjectSettingsRequested;
    private int _selVwap;
    private readonly List<(int Id, double XL, double XR, Rect Anch, Rect Cust, Rect Trash)> _cvHit = [];

    private Geometry? _trashGeo;

    // ───────────────────────── BAR SELECT (T&S): klik świecy wybiera ją i ładuje jej taśmę ─────────────────────────
    /// <summary>Wybrano świecę do taśmy T&amp;S: początek i koniec świecy (s UTC).</summary>
    public event Action<long, long>? BarSelected;
    /// <summary>Tryb BAR SELECT: klik (bez przesunięcia) w świecę wybiera ją.</summary>
    public bool BarSelectOn { get; set; }
    private long _selBarTime = -1;
    /// <summary>Wybrana świeca (czas początku, s UTC) albo -1; do zrzutów i testów.</summary>
    internal long SelectedBar { get => _selBarTime; set { _selBarTime = value; InvalidateBase(); } }

    private bool BarSelectUp(Point p)
    {
        if (!BarSelectOn || _n == 0 || p.X >= PlotW || p.Y > PriceH || (p - _dragStart).Length >= 3) return false;
        SelectBar(Math.Clamp(IndexAtX(p.X), 0, _n - 1));
        return true;
    }

    internal void SelectBar(int i)
    {
        _selBarTime = _c[i].Time;
        BarSelected?.Invoke(_c[i].Time, _c[i].Time + SpanSec);
        InvalidateBase();
    }

    private void DrawBarSelection(DrawingContext dc, double ph)
    {
        if (_selBarTime < 0) return;
        var i = LowerIndex(_selBarTime);
        if (i >= _n || _c[i].Time != _selBarTime) return;
        var x = XCenter(i) - _barW / 2;
        dc.DrawRectangle(VaBrush("VaBrush", 0.07), new Pen(VaBrush("VaBrush", 0.45), 1), new Rect(Math.Floor(x) + 0.5, 0.5, Math.Max(Math.Round(_barW) - 1, 2), ph - 1));
    }

    /// <summary>Zakres cen świec w czasie [from, to) — rama obiektu (jest zawsze, także gdy profil jeszcze się liczy).</summary>
    private (double Lo, double Hi)? PriceSpanOf(long from, long to)
    {
        int i0 = LowerIndex(from), i1 = Math.Min(LowerIndex(to) - 1, _n - 1);
        if (i0 > i1 || i0 >= _n) return null;
        double mn = double.MaxValue, mx = double.MinValue;
        for (var i = i0; i <= i1; i++) { if (_c[i].Low < mn) mn = _c[i].Low; if (_c[i].High > mx) mx = _c[i].High; }
        return (mn, mx);
    }

    /// <summary>Custom VWAP: linia od kotwicy (Anchored: do ostatniej świecy, Custom: do prawej granicy), pionowe linie, pływający pasek Mode (Anchored / Custom) i kosz po zaznaczeniu.</summary>
    private void DrawCustomVwaps(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        _cvHit.Clear();
        if (_va is null) return;
        foreach (var cv in _va.CustomVwaps)
        {
            var iL = LowerIndex(cv.LeftSec);
            if (iL >= _n) continue;
            var iR = cv.Custom ? Math.Min(LowerIndex(cv.RightSec) - 1, _n - 1) : _n - 1;
            if (iR < iL) continue;
            var r = VaVwap.Compute(_c, iL, iR, cv.Cfg, anchored: true);
            var sel = cv.Id == _selVwap;
            var xL = XCenter(iL) - _barW / 2; var xR = cv.Custom ? XOfTime(cv.RightSec) : -1;
            var vp = new Pen(VaBrush("TextSoftBrush", sel ? 0.7 : 0.22), 1) { DashStyle = new DashStyle([2, 3], 0) }; vp.Freeze();
            dc.DrawLine(vp, new Point(Math.Floor(xL) + 0.5, 0), new Point(Math.Floor(xL) + 0.5, ph));
            if (xR >= 0) dc.DrawLine(vp, new Point(Math.Floor(xR) + 0.5, 0), new Point(Math.Floor(xR) + 0.5, ph));
            var name = "CVWAP" + cv.Id;
            var lastShown = Math.Min(iR, last);
            if (lastShown >= iL) DrawVwapSeries(dc, cv.Cfg, "TextBrush", r, iL, first, lastShown, 0, name, pw, ph, lo, hi);
            _vwapFrame.Add((name, "TextBrush", cv.Cfg, r));
            Rect anch = Rect.Empty, cust = Rect.Empty, trash = Rect.Empty;
            if (sel)
            {
                var bx = Math.Clamp(xL + 8, 4, Math.Max(4, pw - 190)); const double by = 8, bh = 22;
                dc.DrawRectangle(_label, new Pen(_line, 1), new Rect(bx, by, 186, bh));
                anch = new Rect(bx + 2, by + 2, 72, bh - 4); cust = new Rect(bx + 76, by + 2, 56, bh - 4); trash = new Rect(bx + 160, by + 1, 24, bh - 2);
                dc.DrawRectangle(cv.Custom ? null : VaBrush("VaBrush", 0.35), null, anch); dc.DrawRectangle(cv.Custom ? VaBrush("VaBrush", 0.35) : null, null, cust);
                var ta = Txt("Anchored", 11, _text); dc.DrawText(ta, new Point(anch.X + 8, anch.Y + 1));
                var tc = Txt("Custom", 11, _text); dc.DrawText(tc, new Point(cust.X + 8, cust.Y + 1));
                _trashGeo ??= (Geometry)Application.Current.FindResource("IconTrash");
                var g = _trashGeo.Clone(); g.Transform = new TransformGroup { Children = { new ScaleTransform(14 / 24.0, 14 / 24.0), new TranslateTransform(trash.X + 5, trash.Y + 4) } };
                dc.DrawGeometry(null, new Pen(_text, 1.2), g);
            }
            _cvHit.Add((cv.Id, xL, xR, anch, cust, trash));
        }
    }

    private void DrawCustomProfiles(DrawingContext dc, double pw, double ph, double lo, double hi)
    {
        _cpHit.Clear();
        if (_va is null) return;
        var pxPerTick = _inst!.TickSize / (hi - lo) * ph;
        foreach (var cp in _va.CustomProfiles)
        {
            if (PriceSpanOf(cp.FromSec, cp.ToSec) is not { } span) continue;
            var x0 = XOfTime(cp.FromSec); var x1 = XOfTime(cp.ToSec);
            if (x1 <= x0 + 1) x1 = x0 + Math.Max(_barW, 4);
            if (x1 < 0 || x0 > pw) continue;
            var yTop = Math.Round(Y(span.Hi + _inst.TickSize / 2, lo, hi, ph)); var yBot = Math.Round(Y(span.Lo - _inst.TickSize / 2, lo, hi, ph));
            var box = new Rect(x0, yTop, x1 - x0, Math.Max(2, yBot - yTop));
            var sel = cp.Id == _selProfile;
            dc.DrawRectangle(VaBrush("VaBrush", sel ? 0.07 : 0.025), new Pen(VaBrush("VaBrush", sel ? 0.8 : 0.3), 1), new Rect(Math.Floor(box.X) + 0.5, box.Y + 0.5, Math.Max(1, Math.Round(box.Width) - 1), Math.Max(1, box.Height - 1)));

            var bar = RangeBar(cp.FromSec, cp.ToSec, out var pend);
            if (pend) _vaPending = true;
            if (bar is not null)
            {
                var step = Math.Max(cp.CustomStep, (int)Math.Ceiling(2.5 / Math.Max(pxPerTick, 1e-6)));
                var pd = VolumeProfile.Build(bar, cp.Field, step, cp.VaPercent);
                DrawProfile(dc, pd, cp.Field, cp.PocOn, cp.VaOn, cp.Labels && box.Width * cp.WidthPercent / 100.0 > 110, "", "VaBrush", x0, 1, box.Width * cp.WidthPercent / 100.0, pw, ph, lo, hi, -1);
                if (cp.ShowTotals)
                {
                    var total = pd.Value.Sum();
                    var t = Txt("Total: " + total.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' '), 9.5, _muted);
                    dc.DrawText(t, new Point(Math.Max(x0 + 4, Math.Min(x1 - t.Width - 4, pw - t.Width - 4)), Math.Min(ph - t.Height - 2, yBot + 3)));
                }
            }
            var trash = Rect.Empty;
            if (sel)
            {
                foreach (var hx in new[] { x0, x1 })
                    dc.DrawRectangle(_text, null, new Rect(hx - 3, box.Top + box.Height / 2 - 10, 6, 20));
                trash = new Rect(Math.Min(box.Right, pw) - 22, box.Top + 3, 20, 20);
                dc.DrawRectangle(_label, new Pen(_line, 1), trash);
                _trashGeo ??= (Geometry)Application.Current.FindResource("IconTrash");
                var g = _trashGeo.Clone(); g.Transform = new TransformGroup { Children = { new ScaleTransform(14 / 24.0, 14 / 24.0), new TranslateTransform(trash.X + 3, trash.Y + 3) } };
                dc.DrawGeometry(null, new Pen(_text, 1.2), g);
            }
            _cpHit.Add((cp.Id, box, trash));
        }
        if (_drawAnchor >= 0 && _mouse is { } m && _drawMode == "profile")
        {
            var i2 = Math.Clamp(IndexAtX(m.X), 0, _n - 1);
            var xa = XCenter(Math.Min(_drawAnchor, i2)) - _barW / 2; var xb = XCenter(Math.Max(_drawAnchor, i2)) + _barW / 2;
            dc.DrawRectangle(VaBrush("VaBrush", 0.1), new Pen(VaBrush("VaBrush", 0.9), 1) { DashStyle = new DashStyle([4, 3], 0) }, new Rect(xa, 0, xb - xa, ph));
        }
        if (_drawMode is not null)
        {
            var t = Txt(_drawMode == "profile" ? (_drawAnchor < 0 ? "Custom profile: click the first candle of the range (Esc cancels)" : "Custom profile: click the last candle of the range") : "Custom VWAP: click the anchor candle (Esc cancels)", 11, _soft);
            dc.DrawText(t, new Point(10, 78));
        }
    }

    /// <summary>Domyślny prawy brzeg Custom VWAP: czasowe 30 świec dalej; V/T: po 30. świecy od kotwicy (albo po ostatniej).</summary>
    private long RightDefault(int i) => Tk ? _c[Math.Min(_n - 1, i + 30)].Time + 1 : _c[i].Time + SpanSec * 30;
    private long RightDefaultSpan(int i) => Tk ? RightDefault(Math.Min(i, _n - 1)) - _c[Math.Min(i, _n - 1)].Time : SpanSec * 30;

    private CustomVwap? SelectedVwap => _va?.CustomVwaps.FirstOrDefault(x => x.Id == _selVwap);

    private void RemoveSelectedVwap()
    {
        if (_va is null || SelectedVwap is not { } sv) return;
        _va.CustomVwaps.Remove(sv); _selVwap = 0;
        _vaChanged?.Invoke(); InvalidateBase();
    }

    private CustomProfile? SelectedProfile => _va?.CustomProfiles.FirstOrDefault(x => x.Id == _selProfile);

    private bool VaMouseDown(Point p, MouseButtonEventArgs e)
    {
        if (_va is null || _n == 0 || p.X >= PlotW || p.Y > PriceH) return false;
        Focus();
        if (_drawMode == "profile")
        {
            var i = Math.Clamp(IndexAtX(p.X), 0, _n - 1);
            if (_drawAnchor < 0) { _drawAnchor = i; InvalidateBase(); return true; }
            var a = Math.Min(_drawAnchor, i); var b = Math.Max(_drawAnchor, i);
            var cp = new CustomProfile { Id = _va.NextId(), FromSec = _c[a].Time, ToSec = _c[b].Time + EdgeSec };
            _va.CustomProfiles.Add(cp); _selProfile = cp.Id; _selVwap = 0; _drawAnchor = -1;
            _drawDone?.Invoke(); _vaChanged?.Invoke();
            return true;
        }
        if (_drawMode == "vwap")
        {
            var i = Math.Clamp(IndexAtX(p.X), 0, _n - 1);
            var cv = new CustomVwap { Id = _va.NextVwapId(), LeftSec = _c[i].Time, RightSec = RightDefault(i) };
            _va.CustomVwaps.Add(cv); _selVwap = cv.Id; _selProfile = 0;
            _drawDone?.Invoke(); _vaChanged?.Invoke();
            return true;
        }
        if (_drawMode is not null) return false;
        if (SelectedVwap is { } sv && _cvHit.FirstOrDefault(h => h.Id == sv.Id) is { Id: > 0 } vh)
        {
            if (!vh.Trash.IsEmpty && vh.Trash.Contains(p)) { RemoveSelectedVwap(); return true; }
            if (vh.Anch.Contains(p)) { sv.Custom = false; _vaChanged?.Invoke(); InvalidateBase(); return true; }
            if (vh.Cust.Contains(p)) { sv.Custom = true; if (sv.RightSec <= sv.LeftSec) sv.RightSec = sv.LeftSec + RightDefaultSpan(LowerIndex(sv.LeftSec)); _vaChanged?.Invoke(); InvalidateBase(); return true; }
            if (Math.Abs(p.X - vh.XL) <= 5) { _dragEdge = 2; CaptureMouse(); if (e.ClickCount == 2) { _dragEdge = -1; ReleaseMouseCapture(); ObjectSettingsRequested?.Invoke("Custom VWAP #" + sv.Id, p); } return true; }
            if (vh.XR >= 0 && Math.Abs(p.X - vh.XR) <= 5) { _dragEdge = 3; CaptureMouse(); return true; }
        }
        foreach (var h in _cvHit)
            if (Math.Abs(p.X - h.XL) <= 5 || (h.XR >= 0 && Math.Abs(p.X - h.XR) <= 5))
            {
                _selVwap = h.Id; _selProfile = 0; InvalidateBase();
                if (e.ClickCount == 2) ObjectSettingsRequested?.Invoke("Custom VWAP #" + h.Id, p);
                return true;
            }
        if (SelectedProfile is { } sp && _cpHit.FirstOrDefault(h => h.Id == sp.Id) is { Box.Width: > 0 } hit)
        {
            if (!hit.Trash.IsEmpty && hit.Trash.Contains(p)) { RemoveSelectedProfile(); return true; }
            if (p.Y >= hit.Box.Top && p.Y <= hit.Box.Bottom)
            {
                if (Math.Abs(p.X - hit.Box.Left) <= 6) { _dragEdge = 0; CaptureMouse(); return true; }
                if (Math.Abs(p.X - hit.Box.Right) <= 6) { _dragEdge = 1; CaptureMouse(); return true; }
            }
        }
        for (var k = _cpHit.Count - 1; k >= 0; k--)
            if (_cpHit[k].Box.Contains(p))
            {
                _selProfile = _cpHit[k].Id; _selVwap = 0; InvalidateBase();
                if (e.ClickCount == 2) ObjectSettingsRequested?.Invoke("Custom profile #" + _selProfile, p);
                return true;
            }
        if (_selProfile != 0 || _selVwap != 0) { _selProfile = 0; _selVwap = 0; InvalidateBase(); }
        return false;
    }

    private bool VaMouseMove(Point p)
    {
        if (_dragEdge is 0 or 1 && SelectedProfile is { } sp)
        {
            var i = Math.Clamp(IndexAtX(p.X), 0, _n - 1);
            if (_dragEdge == 0) sp.FromSec = Math.Min(_c[i].Time, sp.ToSec - EdgeSec);
            else sp.ToSec = Math.Max(_c[i].Time + EdgeSec, sp.FromSec + EdgeSec);
            return true;
        }
        if (_dragEdge >= 2 && SelectedVwap is { } dv)
        {
            var i = Math.Clamp(IndexAtX(p.X), 0, _n - 1);
            if (_dragEdge == 2) { dv.LeftSec = _c[i].Time; if (dv.Custom && dv.RightSec <= dv.LeftSec) dv.RightSec = dv.LeftSec + EdgeSec; }
            else dv.RightSec = Math.Max(_c[i].Time + EdgeSec, dv.LeftSec + EdgeSec);
            return true;
        }
        if (_drawMode is not null) { Cursor = Cursors.Cross; return _drawAnchor >= 0; }
        if (_cvHit.Any(h => Math.Abs(p.X - h.XL) <= 5 || (h.XR >= 0 && Math.Abs(p.X - h.XR) <= 5))) { Cursor = Cursors.SizeWE; return false; }
        if (SelectedProfile is { } s2 && _cpHit.FirstOrDefault(h => h.Id == s2.Id) is { } h2 && p.Y >= h2.Box.Top && p.Y <= h2.Box.Bottom
            && (Math.Abs(p.X - h2.Box.Left) <= 6 || Math.Abs(p.X - h2.Box.Right) <= 6)) Cursor = Cursors.SizeWE;
        else if (_cpHit.Any(h => h.Box.Contains(p))) Cursor = Cursors.Hand;
        else if (Cursor == Cursors.SizeWE || Cursor == Cursors.Hand) Cursor = Cursors.Cross;
        return false;
    }

    private bool VaMouseUp()
    {
        if (_dragEdge < 0) return false;
        _dragEdge = -1;
        _vaChanged?.Invoke();
        return true;
    }

    private void RemoveSelectedProfile()
    {
        if (_va is null || SelectedProfile is not { } sp) return;
        _va.CustomProfiles.Remove(sp); _selProfile = 0;
        _vaChanged?.Invoke(); InvalidateBase();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (DrKeyDown(e.Key)) { e.Handled = true; return; }
        if (e.Key == Key.Delete && _selVwap != 0) { RemoveSelectedVwap(); e.Handled = true; }
        else if (e.Key == Key.Delete && _selProfile != 0) { RemoveSelectedProfile(); e.Handled = true; }
        else if (e.Key == Key.Escape && (_drawMode is not null || _selProfile != 0 || _selVwap != 0))
        {
            _drawAnchor = -1; _selProfile = 0; _selVwap = 0;
            if (_drawMode is not null) _drawDone?.Invoke();
            InvalidateBase(); e.Handled = true;
        }
        else base.OnKeyDown(e);
    }

    // ───────────────────────── zrzuty i kontrola z kodu (te same ścieżki co mysz) ─────────────────────────
    internal int IndexOfTime(long sec) => Math.Min(LowerIndex(sec), _n - 1);
    internal int SelectedProfileId { get => _selProfile; set { _selProfile = value; InvalidateBase(); } }

    /// <summary>Klik w świecę o indeksie <paramref name="candle"/> na wysokości <paramref name="y"/> (jak lewy przycisk myszy).</summary>
    internal bool SimulateClick(int candle, double y, bool bar = false)
    {
        if (!bar) return VaMouseDown(new Point(XCenter(candle), y), new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left));
        _dragStart = new Point(XCenter(candle), y);      // klik bez przesunięcia w trybie BAR SELECT
        return BarSelectOn && BarSelectUp(_dragStart);
    }

    /// <summary>Klik w ikonę kosza zaznaczonego obiektu (po jednym narysowaniu klatki).</summary>
    internal bool SimulateTrashClick()
    {
        var h = _cpHit.FirstOrDefault(x => x.Id == _selProfile);
        if (h.Trash.IsEmpty) return false;
        var c = new Point(h.Trash.X + h.Trash.Width / 2, h.Trash.Y + h.Trash.Height / 2);
        return VaMouseDown(c, new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left));
    }

    internal int SelectedVwapId => _selVwap;

    /// <summary>Klik w pływający pasek zaznaczonego Custom VWAP: "anchored", "custom" albo "trash" (po jednym narysowaniu klatki).</summary>
    internal bool SimulateVwapBar(string what)
    {
        var h = _cvHit.FirstOrDefault(x => x.Id == _selVwap);
        var r = what switch { "anchored" => h.Anch, "custom" => h.Cust, _ => h.Trash };
        if (h.Id == 0 || r.IsEmpty) return false;
        return VaMouseDown(new Point(r.X + r.Width / 2, r.Y + r.Height / 2), new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left));
    }

    /// <summary>Przeciągnięcie lewej (0) albo prawej (1) pionowej linii zaznaczonego Custom VWAP do świecy.</summary>
    internal bool SimulateVwapDrag(int edge, int candle)
    {
        var h = _cvHit.FirstOrDefault(x => x.Id == _selVwap);
        if (h.Id == 0) return false;
        if (!VaMouseDown(new Point(edge == 0 ? h.XL : h.XR, 300), new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)) || _dragEdge != edge + 2) return false;
        VaMouseMove(new Point(XCenter(candle), 300));
        return VaMouseUp();
    }

    /// <summary>Przeciągnięcie prawej/lewej krawędzi zaznaczonego obiektu do świecy <paramref name="candle"/>.</summary>
    internal bool SimulateEdgeDrag(int edge, int candle)
    {
        var h = _cpHit.FirstOrDefault(x => x.Id == _selProfile);
        if (h.Box.Width <= 0) return false;
        var y = h.Box.Top + h.Box.Height / 2;
        if (!VaMouseDown(new Point(edge == 0 ? h.Box.Left : h.Box.Right, y), new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)) || _dragEdge != edge) return false;
        VaMouseMove(new Point(XCenter(candle), y));
        return VaMouseUp();
    }
}
