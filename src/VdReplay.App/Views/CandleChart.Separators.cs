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

    private void DrawTimeSeparators(DrawingContext dc, double pw, double th, int first, int last)
    {
        if (_opt is not { AnySeparator: true } o || _inst is null) return;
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
        }
    }
}
