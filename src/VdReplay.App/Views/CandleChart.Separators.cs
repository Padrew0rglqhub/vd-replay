using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>Separatory czasu: pionowe kreski na granicach roku/miesiąca/tygodnia/dnia handlowego/godziny/minuty/sesji + etykieta przy osi czasu.</summary>
public sealed partial class CandleChart
{
    // ───────────────────────── separatory czasu ─────────────────────────
    /// <summary>Separatory całej serii (liczone raz, w replayu dolicza się ogon) — klatka bierze tylko wycinek widocznych świec.</summary>
    private readonly SeparatorCache _sepCache = new();

    /// <summary>Zajęte poziomo etykiety w tej klatce (lewa, prawa krawędź) — własne separatory omijają etykiety wbudowanych.</summary>
    private readonly List<(double L, double R)> _sepLabels = [];
    private readonly List<long> _occ = [];

    private void DrawTimeSeparators(DrawingContext dc, double pw, double th, int first, int last)
    {
        if (_opt is not { } o || _inst is null) return;
        _sepLabels.Clear();
        if (o.AnySeparator) DrawBuiltInSeparators(dc, pw, th, first, last, o);
        if (o.AnyCustomSeparator && !_iv.IsDays) DrawCustomSeparators(dc, pw, th, first, last, o);
    }

    private void DrawBuiltInSeparators(DrawingContext dc, double pw, double th, int first, int last, ChartOptions o)
    {
        if (_inst is null) return;
        _sepCache.Update(_c, _n, _inst, _iv.IsDays, k => o.Sep(k).Enabled, o.Sessions);
        var marks = _sepCache.Slice(Math.Max(first, 1), last);
        marks = TimeSeparators.Thin(marks, i => XCenter(i) - _barW / 2);
        // linia = jeden prostokąt z kafelkowanym pędzlem wzoru (pióro z DashStyle WPF poszerza każdą kreskę osobno — przy kilkudziesięciu pełnej wysokości
        // separatorach oddalonego wykresu to był główny koszt rastrowania klatki)
        foreach (var m in marks)
        {
            var x = Floor05(XCenter(m.Index) - _barW / 2);
            if (x < 0 || x > pw) continue;
            var s = o.Sep(m.Kind);
            DashedV(dc, OptBrush(s.Color, "MutedBrush"), s.Style, s.Width, x, 0, th);
        }
        var lastRight = double.NegativeInfinity;
        foreach (var m in marks)
        {
            var x = Floor05(XCenter(m.Index) - _barW / 2);
            if (x < 0 || x > pw) continue;
            var s = o.Sep(m.Kind);
            if (!s.ShowLabel) continue;
            var t = Txt(m.Label, 10.5, OptBrush(s.LabelText, "TextBrush"), bold: true);
            var left = Math.Min(x + 2, ActualWidth - t.Width - 8);
            if (left < lastRight + 2) continue;   // etykiety nie nachodzą na siebie
            dc.DrawRectangle(OptBrush(s.LabelBack, "LineStrongBrush"), null, new Rect(left, th + 3, t.Width + 6, 18));
            dc.DrawText(t, new Point(left + 3, th + 12 - t.Height / 2));
            lastRight = left + t.Width + 6;
            _sepLabels.Add((left, lastRight));
        }
    }

    /// <summary>
    /// Własne separatory (godzina + strefa): wystąpienia liczone tylko dla widocznego zakresu świec (<see cref="ZonedTimeOfDay.Occurrences"/>), linia na lewej krawędzi świecy,
    /// w której leży ta chwila (chwila w luce między świecami — na pierwszej świecy po niej, jeśli dzieli ją najwyżej jedna świeca). Linie bliżej niż 6 px jednej definicji są pomijane.
    /// </summary>
    private void DrawCustomSeparators(DrawingContext dc, double pw, double th, int first, int last, ChartOptions o)
    {
        first = Math.Max(first, 1); last = Math.Min(last, _n - 1);
        if (first > last) return;
        var ivSec = Tk ? 0 : _iv.Minutes * 60L;
        var from = _c[first].Time - ivSec; var to = Tk ? (last + 1 < _n ? _c[last + 1].Time : _c[last].Time) : _c[last].Time + ivSec - 1;
        foreach (var s in o.CustomSeparators)
        {
            if (!s.Enabled || s.ZoneInfo is not { } tz) continue;
            _occ.Clear();
            ZonedTimeOfDay.Occurrences(from, to, s.StartMin, tz, s.Days, _occ);
            var line = OptBrush(s.Color, "MutedBrush");
            var lastX = double.NegativeInfinity; var lastIdx = -1;
            foreach (var t in _occ)
            {
                var i = CandleAt(t, ivSec);
                if (i < first || i > last || i == lastIdx) continue;
                lastIdx = i;
                var x = Floor05(XCenter(i) - _barW / 2);
                if (x < 0 || x > pw || x - lastX < 6) continue;
                lastX = x;
                DashedV(dc, line, s.Style, s.Width, x, 0, th);
                if (!s.ShowLabel || s.Name.Length == 0) continue;
                var tx = Txt(s.Name, 10.5, OptBrush(s.LabelText, "TextBrush"), bold: true);
                var left = Math.Min(x + 2, ActualWidth - tx.Width - 8); var right = left + tx.Width + 6;
                var clash = false;
                foreach (var (l, r) in _sepLabels) if (left < r + 2 && right > l - 2) { clash = true; break; }
                if (clash) continue;
                dc.DrawRectangle(OptBrush(s.LabelBack, "LineStrongBrush"), null, new Rect(left, th + 3, tx.Width + 6, 18));
                dc.DrawText(tx, new Point(left + 3, th + 12 - tx.Height / 2));
                _sepLabels.Add((left, right));
            }
        }
    }

    /// <summary>Indeks świecy zawierającej chwilę <paramref name="sec"/>; w luce — następnej, jeśli zaczyna się nie później niż o jedną świecę po niej; inaczej -1.</summary>
    private int CandleAt(long sec, long ivSec)
    {
        if (Tk)
        {
            // V/T: linia na pierwszej świecy otwartej w chwili sec albo po niej
            int a = 0, b = _n;
            while (a < b) { var m = (a + b) >>> 1; if (_c[m].Time < sec) a = m + 1; else b = m; }
            return a < _n ? a : -1;
        }
        int lo = 0, hi = _n;   // pierwsza świeca z Time > sec
        while (lo < hi) { var m = (lo + hi) >>> 1; if (_c[m].Time <= sec) lo = m + 1; else hi = m; }
        var j = lo - 1;
        if (j < 0) return -1;
        if (sec < _c[j].Time + ivSec) return j;
        return lo < _n && _c[lo].Time - sec <= ivSec ? lo : -1;
    }
}
