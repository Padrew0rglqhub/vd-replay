using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Calendar;
using VdReplay.Core.Charting;

namespace VdReplay.App.Views;

/// <summary>
/// Znaczniki kalendarza makro (panel News, przełącznik „Chart markers”): pionowe kreski zdarzeń wysokiej ważności. Opublikowane (≤ czas replaya) — ciągłe,
/// nadchodzące (najwyżej 24 h naprzód) — przerywane w pustym polu za ostatnią świecą. Zdarzenia z tej samej minuty = jedna kreska z „+N”.
/// </summary>
public sealed partial class CandleChart
{
    private const long NewsAheadSec = 24 * 3600;

    /// <summary>X czasu także za ostatnią świecą (przyszłość w pustym polu po prawej).</summary>
    private double XOfTimeExt(long sec)
    {
        if (_n == 0) return double.NaN;
        var end = _c[_n - 1].Time + SpanSec;
        if (Tk && sec >= end) return double.NaN;   // V/T: przyszłość nie ma skali czasu
        return sec < end ? XOfTime(sec) : XCenter(_n - 1) + _barW / 2 + (sec - end) / (double)SpanSec * _barW;
    }

    private void DrawNewsMarkers(DrawingContext dc, double pw, double th, int first, int last)
    {
        if (_hub?.Workspace.NewsMarkers is null || NewsCalendar.Get() is not { } cal || _n == 0) return;
        var now = _hub.TimeUs / 1_000_000L;
        var from = _c[first].Time;
        var to = Math.Max(_c[last].Time + SpanSec, now) + NewsAheadSec;
        var past = Res("PocBrush");
        var lastRight = double.NegativeInfinity;
        foreach (var grp in cal.Range(from, Math.Min(to, now + NewsAheadSec), 1).GroupBy(e => e.UtcSec / 60))
        {
            var e = grp.First();
            var x = Floor05(XOfTimeExt(e.UtcSec));
            if (double.IsNaN(x) || x < 0 || x > pw) continue;
            var released = e.UtcSec <= now;
            DashedV(dc, past, released ? LineKind.Solid : LineKind.Dash, 1, x, 0, th);
            var label = e.Title + (grp.Count() > 1 ? $" +{grp.Count() - 1}" : "");
            var t = Txt(label, 10.5, Res(released ? "OnAccentBrush" : "PocBrush"), bold: true);
            var left = Math.Min(x + 2, pw - t.Width - 8);
            if (left < lastRight + 2) continue;
            dc.DrawRectangle(released ? past : Res("PanelBrush"), released ? null : new Pen(past, 1), new Rect(left, 4, t.Width + 6, 17));
            dc.DrawText(t, new Point(left + 3, 12.5 - t.Height / 2));
            lastRight = left + t.Width + 6;
        }
    }
}
