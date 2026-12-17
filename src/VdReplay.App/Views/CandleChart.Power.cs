using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>Big trades #1–#5: strefy dużego wolumenu wykryte z surowych ticków widocznego zakresu (w replayu tylko do T), rysowane jako obszar albo znacznik (koło, kwadrat, trójkąt) z wolumenem; hover = podświetlenie i dymek.</summary>
public sealed partial class CandleChart
{
    private const long PowerMaxSpanSec = 12 * 3600;
    private readonly Dictionary<(long, int), double> _ptMemo = [];
    private readonly List<(int N, PowerZone Z)> _ptZones = [];
    private readonly Dictionary<(int K, string Day, long Anchor), PowerTrades.Scan> _ptScans = [];
    private long _ptScannedEvicted;
    /// <summary>Pomiary/testy: ile ticków przeskanowały wykrywania Big trades od początku (nie rośnie przy samym przewijaniu w obrębie godziny).</summary>
    internal long PowerTicksScanned => _ptScannedEvicted + _ptScans.Values.Sum(x => (long)x.Scanned);

    /// <summary>
    /// Skan instancji <paramref name="k"/> dla jednej doby. <paramref name="sRth"/> = ustawienia części RTH (null = bez podziału dnia na części; wtedy wszystko liczą ustawienia <paramref name="s"/>);
    /// podział po czasie (okna RTH instrumentu) liczy się raz przy zakładaniu skanu, nie per transakcję.
    /// </summary>
    private PowerTrades.Scan PowerScanFor(int k, string day, long anchorSec, PowerTradeSettings s, PowerTradeSettings? sRth, bool ethOff, bool rthOff, VdReplay.Core.Data.TickDay td, long dayStart)
    {
        var key = (k, day, anchorSec);
        if (_ptScans.TryGetValue(key, out var sc) && sc.Sig == PowerTrades.SigOf(s, sRth, ethOff, rthOff) && ReferenceEquals(sc.Td, td)) return sc;
        if (_ptScans.Count > 64) { _ptScannedEvicted += _ptScans.Values.Sum(x => (long)x.Scanned); _ptScans.Clear(); }
        if (sc is not null) _ptScannedEvicted += sc.Scanned;
        IReadOnlyList<(long From, long To)>? Win(PowerTradeSettings x) => x.StepSessionOrNull is { } ss ? VaSessions.Windows(ss, _inst!, x.CustomFromMin, x.CustomToMin, dayStart - 86400, dayStart + 2 * 86400) : null;
        var parts = sRth is null ? null : VaSessions.Windows(StepSession.Rth, _inst!, 0, 0, dayStart - 86400, dayStart + 2 * 86400);
        return _ptScans[key] = new PowerTrades.Scan(td, anchorSec * 1_000_000L, Win(s), parts, sRth is null ? null : Win(sRth)) { EthOff = ethOff, RthOff = rthOff };
    }

    /// <summary>Strefy wykryte w ostatniej klatce (instancja 1..5, strefa) — czyta je tabela Big trades.</summary>
    internal IReadOnlyList<(int N, PowerZone Z)> PowerZones => _ptZones;
    /// <summary>true = widoczny zakres jest za szeroki na wykrywanie (zbliż wykres).</summary>
    internal bool PowerTooWide { get; private set; }

    private void OnTicksReady(string _) => Dispatcher.BeginInvoke(new Action(InvalidateBase), System.Windows.Threading.DispatcherPriority.Background);

    /// <summary>Znacznik strefy z ostatniej klatki (środek, średnica, kierunek) — do trafienia myszą.</summary>
    private readonly record struct PtHit(int N, PowerZone Z, PtDisplay Mode, double Cx, double Cy, double D, Rect Area, bool Up, long VMax);
    private readonly List<PtHit> _ptHits = [];
    private int _ptHovDrawn = -1;

    /// <summary>Indeks najmniejszego znacznika z <paramref name="hits"/> pod punktem <paramref name="mp"/> (w polu ceny); -1 = żaden.</summary>
    private static int PowerHitAt(List<PtHit> hits, Point? mp, double pw, double ph)
    {
        var hov = -1;
        if (mp is { } mpt && mpt.X >= 0 && mpt.X <= pw && mpt.Y >= 0 && mpt.Y <= ph)
        {
            double best = double.MaxValue;
            for (var h = 0; h < hits.Count; h++)
            {
                var x = hits[h];
                var ok = x.Mode == PtDisplay.Area ? x.Area.Contains(mpt) : PowerMarker.Hit(x.Mode, x.Cx, x.Cy, x.D, x.Up, mpt.X, mpt.Y);
                if (ok && x.D < best) { best = x.D; hov = h; }
            }
        }
        return hov;
    }

    /// <summary>Znacznik pod kursorem według trafień z ostatniej klatki (bez rysowania): wchodzi do klucza rysunku i do decyzji, czy ruch myszy zmienia podświetlenie.</summary>
    private int PowerHoverCandidate() =>
        _ptHits.Count == 0 ? -1 : PowerHitAt(_ptHits, _fixedFraction is { } ff ? new Point(ff.X * PlotW, ff.Y * PriceH) : _mouse, PlotW, PriceH);
    private readonly long[] _ptSeen = new long[5];
    private static System.Media.SoundPlayer? _ptPlayer;

    /// <summary>Indeks (w kolejności rysowania) znacznika pod kursorem w ostatniej klatce; -1 = żaden.</summary>
    internal int PowerHoverIndex { get; private set; } = -1;
    internal IReadOnlyList<string> PowerHoverLines { get; private set; } = [];
    internal int PowerMarkerCount => _ptHits.Count;

    private void DrawPowerTrades(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        _ptZones.Clear(); _ptHits.Clear(); _ptHovDrawn = -1; PowerTooWide = false; PowerHoverIndex = -1; PowerHoverLines = [];
        if (_va is null || _feed is null || _inst is null || !_inst.HasTradeData || !_va.PowerOn) return;
        var tPd = Now();
        var vt = Vt;
        if (Tk && vt is null) return;
        long visFrom = _c[first].Time, visTo = _c[last].Time + SpanSec;
        if (vt is not null)
        {
            // V/T: okno od otwarcia pierwszej widocznej świecy do otwarcia następnej (za ostatnią: czas jej ostatniej transakcji); strefy zależą tylko od czasu transakcji
            visFrom = FloorSec(vt.OpenUs[first]);
            visTo = last + 1 < vt.Count ? CeilSec(vt.OpenUs[last + 1]) : CeilSec(vt.CloseUs[last] + 1);
        }
        // History każdej instancji: ticki tylko od jej granicy; zakres za szeroki (ponad 12 h) liczy się po przycięciu historią
        var fromK = new long[_va.Power.Length];
        var anyWide = false; var minFrom = long.MaxValue;
        for (var k = 0; k < fromK.Length; k++)
        {
            if (!_va.Power[k].Enabled && _va.PowerRth?[k].Enabled != true) continue;
            fromK[k] = Math.Max(visFrom, HistBoundary(_va.Power[k].History));
            if (visTo - fromK[k] > PowerMaxSpanSec) { anyWide = true; fromK[k] = long.MaxValue; continue; }
            minFrom = Math.Min(minFrom, fromK[k]);
        }
        if (anyWide) { PowerTooWide = true; dc.DrawText(Txt("Big trades: zoom in (the range is over 12 hours)", 11, _muted), new Point(10, 94)); if (minFrom == long.MaxValue) return; }
        if (minFrom == long.MaxValue) return;
        var toUs = visTo * 1_000_000L;
        if (_engine is not null) toUs = Math.Min(toUs, _engine.CursorUs + 1);      // ticki <= T
        var store = _feed.Store;
        var tick0 = _inst.TickSize;
        for (var dayStart = M1BuilderFloor(minFrom); dayStart < visTo; dayStart += 86400)
        {
            var day = ReplayEngine.UtcDay(dayStart * 1_000_000L);
            if (!store.HasDay(day)) continue;
            if (!store.TryGetTicks(day, out var td)) { store.PrefetchTicks(day); _vaPending = true; continue; }
            for (var k = 0; k < _va.Power.Length; k++)
            {
                if (fromK[k] == long.MaxValue) continue;
                var s = _va.Power[k]; var sR = _va.PowerRth?[k];
                // dwie części dnia z osobnymi ustawieniami (ETH poza RTH, RTH); wykres RTH nie ma części ETH
                var ethOff = !s.Enabled || (sR is not null && _mode == Core.Charting.SessionMode.Rth);
                var rthOff = sR is not null && !sR.Enabled;
                if (ethOff && (sR is null || rthOff)) continue;
                // skan od pełnej godziny (nie od krawędzi widoku): wynik jest ten sam przy każdym przesunięciu, a kolejne klatki/replay dokładają tylko nowe ticki
                var anchor = Math.Max(dayStart, fromK[k] / 3600 * 3600);
                var sc = PowerScanFor(k, day, anchor, s, sR, ethOff, rthOff, td, dayStart);
                PowerTrades.Advance(sc, toUs, s, tick0, _ptMemo, sR);
                var fromUsK = fromK[k] * 1_000_000L;
                foreach (var z in sc.Zones)
                    if (z.EndUs >= fromUsK && z.EndUs < toUs) _ptZones.Add((k + 1, z));
            }
        }
        PowerAlerts();
        ToolTicks[TP.PowerDetect] += Now() - tPd;
        var tPw = Now();
        var tick = _inst.TickSize;
        // geometria znaczników; rozmiar skaluje się wolumenem między Min i Max (skrajne wolumeny widocznych stref tej instancji)
        var hits = new List<PtHit>();
        var vMins = new long[_va.Power.Length + 1]; var vMaxs = new long[_va.Power.Length + 1];
        Array.Fill(vMins, long.MaxValue);
        foreach (var (n2, z2) in _ptZones) { if (z2.Volume < vMins[n2]) vMins[n2] = z2.Volume; if (z2.Volume > vMaxs[n2]) vMaxs[n2] = z2.Volume; }
        foreach (var (n, z) in _ptZones)
        {
            var s = _va.PowerFor(z.Rth)[n - 1];
            var vMin = vMins[n]; var vMax = vMaxs[n];
            var i0 = Math.Max(0, PowerCandleAt(vt, z.StartUs)); var i1 = Math.Max(0, PowerCandleAt(vt, z.EndUs));
            if (i0 >= _n) continue; i1 = Math.Min(i1, _n - 1);
            var up = z.Buy >= z.Sell;
            if (s.Display == PtDisplay.Area)
            {
                var x0 = XCenter(i0) - _barW / 2; var x1 = XCenter(i1) + _barW / 2;
                var yt = Y(z.PriceHigh + tick / 2, lo, hi, ph); var yb = Y(z.PriceLow - tick / 2, lo, hi, ph);
                if (x1 < 0 || x0 > pw || yb < 0 || yt > ph) continue;
                var rect = new Rect(Math.Floor(x0) + 0.5, Math.Round(yt) + 0.5, Math.Max(2, Math.Round(x1 - x0) - 1), Math.Max(2, Math.Round(yb) - Math.Round(yt) - 1));
                hits.Add(new PtHit(n, z, s.Display, rect.X + rect.Width / 2, rect.Y + rect.Height / 2, Math.Max(rect.Width, rect.Height), rect, up, vMax));
            }
            else
            {
                var iMid = Math.Clamp(PowerCandleAt(vt, (z.StartUs + z.EndUs) / 2), 0, _n - 1);
                var cx = XCenter(iMid); var cy = Y(z.MarkerPrice, lo, hi, ph);
                var d = PowerMarker.Diameter(z.Volume, vMin, vMax, s.MinSizePx, s.MaxSizePx);
                if (cx + d / 2 < 0 || cx - d / 2 > pw || cy + d / 2 < 0 || cy - d / 2 > ph) continue;
                hits.Add(new PtHit(n, z, s.Display, cx, cy, d, new Rect(cx - d / 2, cy - d / 2, d, d), up, vMax));
            }
        }
        // kursor: najmniejszy trafiony znacznik (mały wewnątrz dużego da się wskazać)
        Point? mp = _fixedFraction is { } ff ? new Point(ff.X * pw, ff.Y * ph) : _mouse;
        var hov = PowerHitAt(hits, mp, pw, ph);
        _ptHovDrawn = hov;
        // rysowanie: duże pod małymi
        var order = Enumerable.Range(0, hits.Count).OrderByDescending(h => hits[h].D).ToList();
        foreach (var h in order) DrawPowerMarker(dc, hits[h], h == hov, pw);
        _ptHits.AddRange(hits);
        if (hov >= 0)
        {
            PowerHoverIndex = hov; var x = hits[hov];
            PowerHoverLines = PowerMarker.TipLines(x.N, x.Z, _va.PowerFor(x.Z.Rth)[x.N - 1]);
            // dymek rysuje warstwa nakładki (DrawPowerTip) — zmiana najechanego znacznika unieważnia rysunek, sam ruch w jego obrębie nie
        }
        ToolTicks[TP.PowerDraw] += Now() - tPw;
    }

    private static long FloorSec(long us) => us / 1_000_000L;
    private static long CeilSec(long us) => (us + 999_999L) / 1_000_000L;

    /// <summary>Indeks świecy, w której leży chwila <paramref name="us"/> (µs): czasowa — ostatnia o czasie &lt;= chwila; V/T — wyszukiwanie binarne po czasach otwarcia świec.</summary>
    private int PowerCandleAt(Core.Charting.TickCandleBuilder? vt, long us) => vt is not null ? Math.Min(vt.IndexAt(us), _n - 1) : LowerIndex(us / 1_000_000L + 1) - 1;

    private readonly Dictionary<(string, double, double, string?), Pen> _ptPens = [];
    private readonly Dictionary<(string, double, bool, string?), FormattedText> _ptTexts = [];

    /// <summary>Zamrożone pióro znacznika z pamięci podręcznej (nowe pióro na każdy znacznik w każdej klatce było kosztem rysowania setek stref).</summary>
    private Pen PtPen(string key, string? hex, double opacity, double thickness)
    {
        var k = (key, opacity, thickness, hex);
        if (_ptPens.TryGetValue(k, out var p)) return p;
        if (_ptPens.Count > 200) _ptPens.Clear();
        p = new Pen(ProfBrush(key, hex, opacity), thickness); p.Freeze();
        return _ptPens[k] = p;
    }

    /// <summary>Podpis wolumenu strefy: ten sam tekst/rozmiar/kolor to ten sam FormattedText (tworzenie go dla każdej strefy w każdej klatce zajmowało większość rysowania).</summary>
    private FormattedText PtText(string txt, double size, Brush col, bool bold, string? colorHex)
    {
        var k = (txt, size, bold, colorHex);
        if (_ptTexts.TryGetValue(k, out var t)) return t;
        if (_ptTexts.Count > 600) _ptTexts.Clear();
        return _ptTexts[k] = Txt(txt, size, col, bold);
    }

    private void DrawPowerMarker(DrawingContext dc, PtHit x, bool hot, double pw)
    {
        var s = _va!.PowerFor(x.Z.Rth)[x.N - 1];
        var key = x.Up ? "ImbBuyBrush" : "ImbSellBrush"; var hex = x.Up ? s.UpColor : s.DownColor;
        var op = PowerMarker.Opacity(s.Coloring, x.Z, x.VMax);
        var stroke = PtPen(key, hex, 0.9, 1);
        var fill = ProfBrush(key, hex, Math.Round(op, 2));
        if (hot) { fill = ProfBrush("TextBrush", s.HighlightColor, 0.35); stroke = PtPen("TextBrush", s.HighlightColor, 1, 1.5); }
        var h = Math.Max(x.D, 6) / 2;
        switch (x.Mode)
        {
            case PtDisplay.Area:
                dc.DrawRectangle(hot ? fill : ProfBrush(key, hex, 0.08), hot ? stroke : PtPen(key, hex, 0.6, 1), x.Area);
                break;
            case PtDisplay.Circle: dc.DrawEllipse(fill, stroke, new Point(x.Cx, x.Cy), h, h); break;
            case PtDisplay.Square: dc.DrawRectangle(fill, stroke, new Rect(x.Cx - h, x.Cy - h, 2 * h, 2 * h)); break;
            default:
                var tip = x.Up ? new Point(x.Cx, x.Cy - h) : new Point(x.Cx, x.Cy + h); var by = x.Up ? x.Cy + h : x.Cy - h;
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(tip, true, true); c.LineTo(new Point(x.Cx - h, by), true, false); c.LineTo(new Point(x.Cx + h, by), true, false); }
                g.Freeze();
                dc.DrawGeometry(fill, stroke, g); break;
        }
        if (!s.ShowValue) return;
        var txt = x.Z.Volume.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ');
        var col = ProfBrush("TextBrush", s.ValueColor, 1);
        // GlyphRun zamiast FormattedText: DrawText formatuje linię przy każdym wywołaniu (setki stref = ~50 ms/klatkę przy oddalaniu, pomiar 11.12)
        if (PtGlyphs(txt, s.ValueFontSize, s.ValueBold) is not { } gi)
        {
            var t = PtText(txt, s.ValueFontSize, col, s.ValueBold, s.ValueColor);
            if (x.Mode == PtDisplay.Area)
            {
                var lx0 = Math.Clamp(x.Area.Right - t.Width - 3, 2, pw - t.Width - 6); var ly0 = Math.Max(1, x.Area.Top - t.Height - 2);
                dc.DrawRectangle(VaBrush("InsetBrush", 0.85), null, new Rect(lx0 - 3, ly0, t.Width + 6, t.Height));
                dc.DrawText(t, new Point(lx0, ly0));
            }
            else dc.DrawText(t, new Point(x.Cx - t.Width / 2, x.Cy - t.Height / 2 + (x.Mode == PtDisplay.Triangle ? (x.Up ? h / 4 : -h / 4) : 0)));
            return;
        }
        double tw = gi.Width, th = gi.Height;
        double tx, ty;
        if (x.Mode == PtDisplay.Area)
        {
            // obszar: etykieta nad prawym górnym rogiem strefy, na podkładzie — nie nachodzi na świece
            tx = Math.Clamp(x.Area.Right - tw - 3, 2, pw - tw - 6); ty = Math.Max(1, x.Area.Top - th - 2);
            dc.DrawRectangle(VaBrush("InsetBrush", 0.85), null, new Rect(tx - 3, ty, tw + 6, th));
        }
        else { tx = x.Cx - tw / 2; ty = x.Cy - th / 2 + (x.Mode == PtDisplay.Triangle ? (x.Up ? h / 4 : -h / 4) : 0); }
        dc.DrawGlyphRun(col, new GlyphRun(gi.Face, 0, false, s.ValueFontSize, (float)VisualTreeHelper.GetDpi(this).PixelsPerDip, gi.Glyphs, new Point(tx, ty + gi.Baseline), gi.Adv, null, null, null, null, null, null));
    }

    private GlyphTypeface? _ptFace, _ptFaceBold;
    private bool _ptFaceTried;
    private readonly Dictionary<(string, double, bool), (GlyphTypeface Face, ushort[] Glyphs, double[] Adv, double Width, double Height, double Baseline)> _ptGlyphs = [];

    /// <summary>Glify napisu wolumenu (krój jak FormattedText: zwykły albo SemiBold); null = krój bez GlyphTypeface (wtedy FormattedText).</summary>
    private (GlyphTypeface Face, ushort[] Glyphs, double[] Adv, double Width, double Height, double Baseline)? PtGlyphs(string s, double size, bool bold)
    {
        var k = (s, size, bold);
        if (_ptGlyphs.TryGetValue(k, out var v)) return v;
        if (!_ptFaceTried)
        {
            _ptFaceTried = true;
            _face.TryGetGlyphTypeface(out _ptFace);
            new Typeface(_face.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal).TryGetGlyphTypeface(out _ptFaceBold);
        }
        var gt = bold ? _ptFaceBold : _ptFace;
        if (gt is null) return null;
        var map = gt.CharacterToGlyphMap;
        var g = new ushort[s.Length]; var adv = new double[s.Length]; double w = 0;
        for (var i = 0; i < s.Length; i++)
        {
            g[i] = map.TryGetValue(s[i], out var gi) ? gi : (map.TryGetValue('?', out var q) ? q : (ushort)0);
            adv[i] = gt.AdvanceWidths[g[i]] * size; w += adv[i];
        }
        if (_ptGlyphs.Count > 2000) _ptGlyphs.Clear();
        // wysokość i linia bazowa jak w FormattedText (odstęp wierszy rodziny czcionek)
        var lh = _face.FontFamily.LineSpacing * size; var bl = _face.FontFamily.Baseline * size;
        return _ptGlyphs[k] = (gt, g, adv, w, lh, bl);
    }

    /// <summary>Dymek nad znacznikiem: „#N” i wartości wybrane w Info content, w kolorze kierunku, na tle panelu.</summary>
    private void DrawPowerTip(DrawingContext dc, PtHit x, double pw, double ph)
    {
        var s = _va!.PowerFor(x.Z.Rth)[x.N - 1];
        var key = x.Up ? "ImbBuyBrush" : "ImbSellBrush";
        var brush = ProfBrush(key, x.Up ? s.UpColor : s.DownColor, 1);
        var texts = PowerHoverLines.Select(l => Txt(l, 11, brush)).ToList();
        double w = texts.Max(t => t.Width), lh = texts[0].Height;
        var boxH = lh * texts.Count + 8; var boxW = w + 16;
        var bx = Math.Clamp(x.Cx - boxW / 2, 2, Math.Max(2, pw - boxW - 2));
        var by = x.Area.Top - boxH - 6;
        if (by < 2) by = Math.Min(x.Area.Bottom + 6, ph - boxH - 2);
        dc.DrawRoundedRectangle(VaBrush("InsetBrush", 0.94), new Pen(VaBrush("LineStrongBrush", 1), 1), new Rect(bx, by, boxW, boxH), 6, 6);
        for (var i = 0; i < texts.Count; i++) dc.DrawText(texts[i], new Point(bx + (boxW - texts[i].Width) / 2, by + 4 + i * lh));
    }

    /// <summary>Dźwięk nowych stref podczas odtwarzania replaya (tylko instancje z włączonym dźwiękiem, jeden dźwięk na kierunek w klatce).</summary>
    private void PowerAlerts()
    {
        if (_engine is null || _va is null) return;
        for (var k = 0; k < _va.Power.Length; k++)
        {
            var s = _va.Power[k]; var sr = _va.PowerFor(true)[k];
            if (!s.Enabled && !sr.Enabled) { _ptSeen[k] = 0; continue; }
            if (s.SoundUpOn || s.SoundDownOn || sr.SoundUpOn || sr.SoundDownOn)
            {
                var fresh = PowerMarker.NewForAlert(_ptZones.Where(q => q.N == k + 1).Select(q => q.Z), _ptSeen[k], _engine.Playing);
                // dźwięk wg ustawień części, do której należy strefa
                var up = fresh.FirstOrDefault(z => z.Buy >= z.Sell && (z.Rth ? sr : s).SoundUpOn);
                var down = fresh.FirstOrDefault(z => z.Buy < z.Sell && (z.Rth ? sr : s).SoundDownOn);
                if (up is not null) PlayPower((up.Rth ? sr : s).SoundUpFile);
                if (down is not null) PlayPower((down.Rth ? sr : s).SoundDownFile);
            }
            _ptSeen[k] = _engine.CursorUs;
        }
    }

    private static void PlayPower(string file)
    {
        try
        {
            if (file.Length > 0 && System.IO.File.Exists(file)) { _ptPlayer?.Dispose(); _ptPlayer = new System.Media.SoundPlayer(file); _ptPlayer.Play(); }
            else System.Media.SystemSounds.Asterisk.Play();
        }
        catch { /* brak dźwięku nie psuje wykresu */ }
    }

    /// <summary>Zrzuty/testy: ustawia kursor na środku znacznika o numerze <paramref name="h"/> (w kolejności z <c>PowerZones</c>, po jednym narysowaniu klatki).</summary>
    internal bool SimulatePowerHover(int h)
    {
        if (h < 0 || h >= _ptHits.Count) return false;
        _mouse = new Point(_ptHits[h].Cx, _ptHits[h].Cy); _fixedFraction = null; InvalidateBase(); return true;
    }

    /// <summary>Indeks największego znacznika w ostatniej klatce (do zrzutu dymka).</summary>
    internal int LargestPowerMarker => _ptHits.Count == 0 ? -1 : Enumerable.Range(0, _ptHits.Count).MaxBy(i => _ptHits[i].Z.Volume);

    private static long M1BuilderFloor(long sec) => VdReplay.Core.Data.M1Builder.FloorDiv(sec, 86400) * 86400;
}
