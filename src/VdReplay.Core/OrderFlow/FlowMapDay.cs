using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>Dzień handlowy (ETH): od 18:00 NY poprzedniego dnia do 17:00 NY; <see cref="RthOpen"/>/<see cref="RthClose"/> = godziny sesji kasowej instrumentu tego dnia.</summary>
public readonly record struct FlowDay(long From, long To, long RthOpen, long RthClose)
{
    /// <summary>Tydzień handlowy: poniedziałek (numer dnia) daty końca dnia w NY — niedziela 18:00 należy już do tygodnia poniedziałkowego dnia.</summary>
    public long WeekKey
    {
        get
        {
            var d = MarketTime.ToNewYork(To - 1).Date;
            return (long)(d.AddDays(-(((int)d.DayOfWeek + 6) % 7)) - DateTime.UnixEpoch).TotalDays;
        }
    }
}

/// <summary>Sesje Flow map w strefie NY z DST z bazy stref czasowych (bez ręcznego offsetu): Globex = od 18:00 do otwarcia RTH, NY = RTH instrumentu.</summary>
public static class FlowSessions
{
    public static List<FlowDay> Days(Instrument inst, long fromSec, long toSec)
    {
        var eth = VaSessions.Windows(StepSession.Eth, inst, 0, 0, fromSec, toSec);
        var rth = VaSessions.Windows(StepSession.Rth, inst, 0, 0, fromSec - 86400, toSec + 86400);
        var res = new List<FlowDay>(eth.Count);
        foreach (var (f, t) in eth)
        {
            var w = rth.FirstOrDefault(x => x.From >= f && x.From < t);
            if (w.From == 0 && w.To == 0) continue;
            res.Add(new FlowDay(f, t, w.From, w.To));
        }
        return res;
    }

    /// <summary>Ostatni dzień, który się zaczął (From &lt;= ref); -1 = brak.</summary>
    public static int CurrentIndex(IReadOnlyList<FlowDay> days, long refSec)
    {
        var ix = -1;
        for (var i = 0; i < days.Count; i++) if (days[i].From <= refSec) ix = i;
        return ix;
    }

    /// <summary>Minuty po północy NY chwili <paramref name="sec"/> (DST z bazy stref).</summary>
    public static int EtMin(long sec, ref MarketTime.OffsetCursor ny)
    {
        var local = sec + ny.At(sec);
        return (int)(((local / 60) % 1440 + 1440) % 1440);
    }

    public static int EtMin(long sec) { var ny = new MarketTime.OffsetCursor(MarketTime.NewYork); return EtMin(sec, ref ny); }
}

/// <summary>
/// Poziomy jednego dnia handlowego liczone jednym przebiegiem po minutach (M1): high/low overnight, IB (60 min) i opening range Azji/Londynu/NY, otwarcia sesji oraz VWAP-y
/// (Azja, Londyn, NY, 24H od 18:00) jako seria minutowa. Ten sam przebieg dla dnia bieżącego (przyrost = ponowne przejście po ≤ 1380 minutach) i zakończonych.
/// </summary>
public sealed class FlowDayAgg
{
    public bool OnHas; public double OnH, OnL; public long OnStart;
    public readonly bool[] IbHas = new bool[3], IbDone = new bool[3], OrHas = new bool[3], OrDone = new bool[3];
    public readonly double[] IbH = new double[3], IbL = new double[3], OrH = new double[3], OrL = new double[3];
    public readonly long[] IbT = [-1, -1, -1], OrT = [-1, -1, -1];
    /// <summary>Otwarcia: 0 Azja, 1 Londyn, 2 NY, 3 Globex (18:00).</summary>
    public readonly double[] OpenP = new double[4];
    public readonly long[] OpenT = [-1, -1, -1, -1];
    public readonly List<long> VwTime = [];
    /// <summary>Serie VWAP: 0 Azja, 1 Londyn, 2 NY, 3 24H (NaN = brak).</summary>
    public readonly List<double>[] Vw = [[], [], [], []];

    public static FlowDayAgg Build(IReadOnlyList<M1Bar> bars, Instrument inst, FlowMapSettings s)
    {
        var a = new FlowDayAgg();
        var ny = new MarketTime.OffsetCursor(MarketTime.NewYork);
        var nyOpen = (int)inst.RthOpen.TotalMinutes;
        int[] start = [s.AsiaStartMin, s.LondonStartMin, nyOpen];
        var orm = Math.Max(1, s.OrMins);
        double gPv = 0, gV = 0, asPv = 0, asV = 0, loPv = 0, loV = 0, nyPv = 0, nyV = 0;
        bool asOn = false, loOn = false, nyOn = false;
        for (var bi = 0; bi < bars.Count; bi++)
        {
            var b = bars[bi];
            var m = FlowSessions.EtMin(b.Time, ref ny);
            if (bi == 0)
            {
                a.OnH = b.High; a.OnL = b.Low; a.OnHas = true; a.OnStart = b.Time;
                a.OpenP[3] = b.Open; a.OpenT[3] = b.Time;
            }
            else if (m >= 1080 || m < nyOpen) { a.OnH = Math.Max(a.OnH, b.High); a.OnL = Math.Min(a.OnL, b.Low); }
            for (var i = 0; i < 3; i++)
            {
                var off = (m - start[i] + 1440) % 1440;
                if (off < 60)
                {
                    if (!a.IbHas[i]) { a.IbH[i] = b.High; a.IbL[i] = b.Low; a.IbHas[i] = true; a.IbT[i] = b.Time; }
                    a.IbH[i] = Math.Max(a.IbH[i], b.High); a.IbL[i] = Math.Min(a.IbL[i], b.Low);
                }
                else if (a.IbHas[i]) a.IbDone[i] = true;
                if (off < orm)
                {
                    if (!a.OrHas[i]) { a.OrH[i] = b.High; a.OrL[i] = b.Low; a.OrHas[i] = true; a.OrT[i] = b.Time; a.OpenP[i] = b.Open; a.OpenT[i] = b.Time; }
                    a.OrH[i] = Math.Max(a.OrH[i], b.High); a.OrL[i] = Math.Min(a.OrL[i], b.Low);
                }
                else if (a.OrHas[i]) a.OrDone[i] = true;
            }
            if (!asOn && m >= s.AsiaStartMin && m >= 1080) asOn = true;
            if (!loOn && m >= s.LondonStartMin && m < 1080) loOn = true;
            if (!nyOn && m >= nyOpen && m < 1080) nyOn = true;
            var pv = (b.High + b.Low + b.Close) / 3 * b.Volume; double v = b.Volume;
            gPv += pv; gV += v;
            if (asOn) { asPv += pv; asV += v; }
            if (loOn) { loPv += pv; loV += v; }
            if (nyOn) { nyPv += pv; nyV += v; }
            a.VwTime.Add(b.Time);
            a.Vw[0].Add(asOn && asV > 0 ? asPv / asV : double.NaN);
            a.Vw[1].Add(loOn && loV > 0 ? loPv / loV : double.NaN);
            a.Vw[2].Add(nyOn && nyV > 0 ? nyPv / nyV : double.NaN);
            a.Vw[3].Add(gV > 0 ? gPv / gV : double.NaN);
        }
        return a;
    }
}
