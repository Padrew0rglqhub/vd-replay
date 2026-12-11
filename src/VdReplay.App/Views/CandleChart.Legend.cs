using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Legenda wskaźników: wiersz „nazwa + parametry + wartości” (Volume pod linią OHLC głównego wykresu,
/// Delta/CVD w lewym górnym rogu swojego podokna). Po najechaniu na wiersz pojawiają się przyciski: oko (ukryj/pokaż), zębatka
/// (ustawienia tylko tego wskaźnika), {} (kod; wbudowane — wyszarzony), kosz (usuń z wykresu). Pod legendą głównego wykresu
/// przycisk ^ / v zwija nazwy wszystkich wskaźników. Wszystko rysuje warstwa legendy nakładki — najechanie nie przebudowuje wykresu.
/// </summary>
public sealed partial class CandleChart
{
    /// <summary>Akcje przycisków wiersza, w kolejności rysowania.</summary>
    internal static readonly string[] LegendActions = ["eye", "gear", "code", "trash"];
    private const string ToggleId = "^";
    private const double LgRowH = 18, LgBtnW = 20;

    private readonly record struct LgRow(string Id, Rect Row, Rect[] Btns);
    private readonly List<LgRow> _lgRows = [];
    private Rect _lgToggle = Rect.Empty;
    private (string? Id, int Btn) _lgHover = (null, -1);
    private Pen? _icoPen, _icoPenDim, _rowPen;
    private Brush? _hoverBack, _hiddenName;
    private readonly Dictionary<string, Geometry> _icons = [];

    /// <summary>Klik w legendzie wskaźników: (id wskaźnika, akcja eye/gear/code/trash/collapse, prostokąt wiersza w układzie wykresu).
    /// Dwuklik w wiersz albo na słupki/linię wskaźnika = gear.</summary>
    public event Action<string, string, Rect>? IndicatorAction;

    private Geometry Ico(string key) => _icons.TryGetValue(key, out var g) ? g : _icons[key] = (Geometry)Application.Current.FindResource(key);

    private void EnsureLegendTools()
    {
        if (_icoPen is not null) return;
        Pen P(Brush b) { var p = new Pen(b, 1.7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }
        _icoPen = P(_soft); _icoPenDim = P(Dim(_muted, 0.45));
        _rowPen = new Pen(Res("LineStrongBrush"), 1); _rowPen.Freeze();
        _hoverBack = Res("HoverBrush"); _hiddenName = Dim(_muted, 0.6);
        RenderOptions.SetEdgeMode(_ovLegend, EdgeMode.Unspecified);   // ikony i zaokrąglone tła wygładzone (wykres rysuje ostro)
    }

    private void DrawIcon(DrawingContext dc, string key, Rect r, Pen pen, double size = 14)
    {
        var s = size / 24.0;
        dc.PushTransform(new MatrixTransform(s, 0, 0, s, r.X + (r.Width - size) / 2, r.Y + (r.Height - size) / 2));
        dc.DrawGeometry(null, pen, Ico(key));
        dc.Pop();
    }

    private static string PaneId(PaneKind k) => k == PaneKind.Delta ? IndicatorRegistry.Delta : IndicatorRegistry.Cvd;

    /// <summary>Wiersz legendy jednego wskaźnika od (x, y); zwraca prostokąt wiersza. Przyciski za nazwą i parametrami (stoją w miejscu, gdy wartości się zmieniają), wartości za nimi.</summary>
    private Rect DrawIndicatorRow(DrawingContext dc, IndicatorDef d, double x, double y, Action<Action<string, string, Brush>>? values, Brush back)
    {
        EnsureLegendTools();
        var hidden = _ind!.IsHidden(d.Id) || IndOffByInterval(d.Id);   // ukryty okiem albo interwał poza „Visibility”: wiersz wyszarzony
        var hov = _lgHover.Id == d.Id;
        var name = Txt(d.Name, 11, hidden ? _hiddenName! : _soft, bold: true);
        var p = d.Params(_ind);
        var par = p.Length > 0 ? Txt(p, 11, hidden ? _hiddenName! : _muted) : null;
        var vals = new List<(FormattedText Cap, FormattedText Val)>();
        if (!hidden && values is not null) values((cap, val, b) => vals.Add((Txt(cap, 10.5, _muted), Txt(val, 10.5, b))));

        var cx = x + 6;
        var nameX = cx; cx += name.Width;
        FormattedText? ai = null; var aiX = 0.0;
        if (d.Ai) { ai = Txt("AI", 9.5, _onAccent, bold: true); cx += 5; aiX = cx; cx += ai.Width + 8; }
        var parX = 0.0;
        if (par is not null) { cx += 5; parX = cx; cx += par.Width; }
        var btns = new Rect[LegendActions.Length];
        for (var i = 0; i < btns.Length; i++) btns[i] = Rect.Empty;
        var nb = hov ? btns.Length : hidden ? 1 : 0;   // ukryty: przekreślone oko widać zawsze, reszta po najechaniu
        if (nb > 0)
        {
            cx += 6;
            for (var i = 0; i < nb; i++) { btns[i] = new Rect(cx, y, LgBtnW, LgRowH); cx += LgBtnW + 1; }
            cx -= 1;
        }
        var valX = cx + 10;
        if (vals.Count > 0)
        {
            cx = valX;
            foreach (var (c, v) in vals) cx += c.WidthIncludingTrailingWhitespace + (c.Text.Length > 0 ? 3 : 0) + v.Width + 10;
            cx -= 10;
        }
        var row = new Rect(x, y, cx + 6 - x, LgRowH);

        if (hov) dc.DrawRoundedRectangle(_label, _rowPen, row, 4, 4);
        else dc.DrawRoundedRectangle(back, null, row, 3, 3);
        double Ty(FormattedText t) => y + (LgRowH - t.Height) / 2;
        dc.DrawText(name, new Point(nameX, Ty(name)));
        if (ai is not null)
        {
            dc.DrawRoundedRectangle(hidden ? _hiddenName : _up, null, new Rect(aiX, y + 3, ai.Width + 8, LgRowH - 6), 3, 3);
            dc.DrawText(ai, new Point(aiX + 4, Ty(ai)));
        }
        if (par is not null) dc.DrawText(par, new Point(parX, Ty(par)));
        for (var i = 0; i < nb; i++)
        {
            var code = LegendActions[i] == "code";
            var disabled = code && d.BuiltIn;
            if (hov && _lgHover.Btn == i && !disabled) dc.DrawRoundedRectangle(_hoverBack, null, btns[i], 3, 3);
            var key = LegendActions[i] switch { "eye" => hidden ? "IconEyeOff" : "IconEye", "gear" => "IconGear", "code" => "IconCode", _ => "IconTrash" };
            DrawIcon(dc, key, btns[i], disabled ? _icoPenDim! : _icoPen!);
        }
        var vx = valX;
        foreach (var (c, v) in vals)
        {
            dc.DrawText(c, new Point(vx, Ty(c))); vx += c.WidthIncludingTrailingWhitespace + (c.Text.Length > 0 ? 3 : 0);
            dc.DrawText(v, new Point(vx, Ty(v))); vx += v.Width + 10;
        }
        _lgRows.Add(new LgRow(d.Id, row, btns));
        return row;
    }

    /// <summary>Wiersze wskaźników głównego wykresu pod linią OHLC i przycisk ^ / v zwijający całą legendę wskaźników.</summary>
    private void DrawMainIndicators(DrawingContext dc, int idx, double y)
    {
        if (_ind is null) return;
        var added = IndicatorRegistry.Added(_ind).ToList();
        if (added.Count == 0) return;
        EnsureLegendTools();
        _legendBack ??= Dim(_bg, 0.9);
        if (!_ind.LegendCollapsed)
            foreach (var d in added.Where(a => a.Placement == IndicatorPlacement.Main))
            {
                Action<Action<string, string, Brush>>? vals = d.Id == IndicatorRegistry.Volume
                    ? part => { ref readonly var k = ref _c[Math.Clamp(idx, 0, _n - 1)]; part("", k.Volume.ToString("N0", Inv).Replace(',', ' '), k.Close >= k.Open ? _up : _soft); }
                    : !d.BuiltIn ? CustomLegendValues(d.Id, idx, true) : null;
                y = DrawIndicatorRow(dc, d, 4, y, vals, _legendBack).Bottom + 2;
            }
        var collapsed = _ind.LegendCollapsed;
        var cnt = collapsed ? Txt(added.Count.ToString(Inv), 10.5, _soft) : null;
        var t = new Rect(4, y + 1, collapsed ? 22 + cnt!.Width + 2 : 22, 16);
        dc.DrawRoundedRectangle(_lgHover.Id == ToggleId ? _label : _legendBack, _rowPen, t, 3, 3);
        DrawIcon(dc, collapsed ? "IconChevronDown" : "IconChevronUp", new Rect(t.X + 1, t.Y, 20, t.Height), _icoPen!, 13);
        if (cnt is not null) dc.DrawText(cnt, new Point(t.X + 20, t.Y + (t.Height - cnt.Height) / 2));
        _lgToggle = t;
    }

    /// <summary>Dymek najechanego przycisku legendy (rysowany na końcu, nad wszystkim).</summary>
    private void DrawLegendTip(DrawingContext dc)
    {
        var (id, btn) = _lgHover;
        if (id is null) return;
        Rect r; string text;
        if (id == ToggleId) { if (_lgToggle.IsEmpty) return; r = _lgToggle; text = _ind is { LegendCollapsed: true } ? "Show indicator legend" : "Hide indicator legend"; }
        else
        {
            if (btn < 0) return;
            var row = _lgRows.FirstOrDefault(x => x.Id == id);
            if (row.Btns is null || btn >= row.Btns.Length || row.Btns[btn].IsEmpty) return;
            r = row.Btns[btn];
            var builtIn = IndicatorRegistry.Find(id)?.BuiltIn ?? true;
            text = LegendActions[btn] switch
            {
                "eye" => _ind!.IsHidden(id) ? "Show" : "Hide",
                "gear" => "Settings",
                "code" => builtIn ? "Built-in indicator" : "Source code",
                _ => "Remove",
            };
        }
        var tt = Txt(text, 11, _soft);
        var box = new Rect(r.X, r.Bottom + 4, tt.Width + 16, tt.Height + 8);
        dc.DrawRoundedRectangle(_label, _rowPen, box, 5, 5);
        dc.DrawText(tt, new Point(box.X + 8, box.Y + 4));
    }

    /// <summary>Co leży pod punktem w legendzie: (id wskaźnika albo „^”, indeks przycisku; -1 = sam wiersz).</summary>
    private (string? Id, int Btn) LegendHitTest(Point p)
    {
        if (!_lgToggle.IsEmpty && _lgToggle.Contains(p)) return (ToggleId, 0);
        foreach (var r in _lgRows)
        {
            if (!r.Row.Contains(p)) continue;
            for (var i = 0; i < r.Btns.Length; i++) if (!r.Btns[i].IsEmpty && r.Btns[i].Contains(p)) return (r.Id, i);
            return (r.Id, -1);
        }
        return (null, -1);
    }

    /// <summary>Ruch myszy nad legendą: zmiana najechanego wiersza/przycisku przerysowuje tylko warstwę legendy. true = mysz nad legendą.</summary>
    private bool LegendMouseMove(Point p)
    {
        var h = LegendHitTest(p);
        if (h != _lgHover) _lgHover = h;
        if (h.Id is null) return false;
        Cursor = h.Btn >= 0 ? Cursors.Hand : Cursors.Arrow;
        return true;
    }

    private (string? Id, int Btn) _lgPressed = (null, -1);

    /// <summary>Wciśnięcie na legendzie tylko zapamiętuje cel; akcja idzie przy puszczeniu (<see cref="LegendMouseUp"/>) —
    /// popup zębatka otwarty przy wciśnięciu znikał po chwili, bo puszczenie przycisku go zamykało.</summary>
    private bool LegendMouseDown(Point p, MouseButtonEventArgs e)
    {
        var hit = LegendHitTest(p);
        _lgPressed = hit;
        return hit.Id is not null;
    }

    private bool LegendMouseUp(Point p)
    {
        var pressed = _lgPressed;
        _lgPressed = (null, -1);
        if (pressed.Id is null) return false;
        var (id, btn) = LegendHitTest(p);
        if (id != pressed.Id || btn != pressed.Btn) return true;   // puszczone poza tym samym przyciskiem = nic
        if (id == ToggleId) IndicatorAction?.Invoke("", "collapse", _lgToggle);
        else if (btn >= 0) IndicatorAction?.Invoke(id, LegendActions[btn], _lgRows.First(r => r.Id == id).Row);   // ustawienia tylko przez zębatka (dwuklik usunięty na prośbę Kacpra)
        return true;
    }

    /// <summary>Dwuklik na słupki/linię wskaźnika: podokno Delta/CVD albo słupek wolumenu pod kursorem; null = nic.</summary>
    private string? IndicatorAt(Point p)
    {
        if (_ind is null || !_frOk || p.X < 0 || p.X > PlotW) return null;
        var panes = ActivePanes();
        for (var k = 0; k < panes.Count; k++) { var (y0, h) = _paneGeo[k]; if (p.Y >= y0 && p.Y <= y0 + h) return panes[k].Id; }
        if (!ShowVolume || p.Y > _fr.Ph || _n == 0) return null;
        var i = Math.Clamp(IndexAtX(p.X), 0, _n - 1);
        if (Math.Abs(p.X - XCenter(i)) > Math.Max(2, _barW * 0.35 + 1)) return null;
        long vmax = 1;
        for (var j = _fr.First; j <= _fr.Last; j++) if (_c[j].Volume > vmax) vmax = _c[j].Volume;
        var bh = Math.Max(1, _c[i].Volume / (double)vmax * _fr.Ph * VolumeFrac);
        return p.Y >= _fr.Ph - bh - 2 ? IndicatorRegistry.Volume : null;
    }

    /// <summary>Prostokąt wiersza legendy wskaźnika (do zakotwiczenia okienka ustawień); pusty, gdy wiersz niewidoczny (np. legenda zwinięta).</summary>
    internal Rect LegendRowOf(string id) => _lgRows.FirstOrDefault(r => r.Id == id).Row;

    /// <summary>Odświeża samą warstwę legendy (zwinięcie ^ / v) — rysunek wykresu zostaje w pamięci.</summary>
    public void RefreshLegend() { _kLegend = null; UpdateOverlay(false); }

    /// <summary>Zrzuty/testy: najechanie na wiersz legendy (btn -1 = sam wiersz) albo na przycisk ^ (id „^”).</summary>
    internal void SimulateLegendHover(string? id, int btn) { _lgHover = (id, btn); _kLegend = null; UpdateOverlay(false); }

    /// <summary>Testy: klik w przycisk wiersza legendy, jakby myszą (wymaga narysowanej legendy z tym wierszem).</summary>
    internal bool SimulateLegendClick(string id, string action)
    {
        if (id == ToggleId) { if (_lgToggle.IsEmpty) return false; IndicatorAction?.Invoke("", "collapse", _lgToggle); return true; }
        var row = _lgRows.FirstOrDefault(r => r.Id == id);
        if (row.Btns is null) return false;
        IndicatorAction?.Invoke(id, action, row.Row);
        return true;
    }
}
