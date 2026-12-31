using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>Silny flip: 10 s transakcji agresorów jednostronnych w co najmniej FlipPct % na co najmniej FlipMin kontraktach, po przeciwnej stronie niż poprzedni silny stan. Papierowy wynik: wejście na kolejnej transakcji, stop 15 pkt, potem trail 20 pkt, koniec po 60 min.</summary>
public sealed class FlowFlip
{
    public long TimeUs, EntryUs, ExitUs;
    public int Dir, Pct, Cts;
    public double Entry, Best, Stop = -15, Exit, Pts, Last;
    public bool In, Done;
    /// <summary>Wynik papierowy w punktach (po kosztach 1 pkt); dla trwającego: stan na ostatniej transakcji ≤ kursor.</summary>
    public double Result => Done ? Pts : In ? (Last - Entry) * Dir - 1 : 0;
}

/// <summary>
/// Skaner silnych flipów po tickach (przyrostowy): okno 10 s liczone wstecz od każdej transakcji, więc flip powstaje dopiero na transakcji, po której okno jest w całości nie późniejsze niż kursor.
/// Flipy tylko w oknie wejść [<see cref="EntryFrom"/>, <see cref="EntryTo"/>) czasu NY (w minutach), stan jednostronności liczy się od rozgrzewki.
/// </summary>
public sealed class FlowFlipScan
{
    public const int EntryFrom = 570, EntryTo = 720;
    private readonly Queue<(long T, int Sv)> _q = new();
    private double _buy, _sell;
    private int _state;
    private int _pos = -1;
    private long _lastUs = long.MinValue;
    public readonly List<FlowFlip> Flips = [];
    public TickDay? Day { get; private set; }
    public int Pct { get; private set; }
    public int Min { get; private set; }
    /// <summary>Kupno i sprzedaż agresorów z 10 s kończących się na <paramref name="us"/> (do ostatniej przetworzonej transakcji; taśma w panelu).</summary>
    public (double Buy, double Sell) TapeAt(long us)
    {
        double b = 0, s = 0;
        foreach (var (t, sv) in _q) if (t >= us - 10_000_000L && t <= us) { if (sv > 0) b += sv; else s -= sv; }
        return (b, s);
    }

    public bool Matches(TickDay td, int pct, int min) => ReferenceEquals(Day, td) && Pct == pct && Min == min;

    public void Reset(TickDay td, int pct, int min)
    {
        _q.Clear(); _buy = _sell = 0; _state = 0; _pos = -1; _lastUs = long.MinValue; Flips.Clear(); Day = td; Pct = pct; Min = min;
    }

    public bool CanAdvanceTo(long toUs) => toUs >= _lastUs;

    private static int Lower(TickDay td, long us)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] < us) lo = m + 1; else hi = m; }
        return lo;
    }

    /// <summary>Przetwarza transakcje o czasie w [fromUs, toUs] (zamknięty koniec = tick kursora). <paramref name="etOffsetSec"/> = przesunięcie NY od UTC w sekundach (minuta ET = (czas + offset) / 60 mod 1440).</summary>
    public void Advance(long fromUs, long toUs, int etOffsetSec)
    {
        var td = Day; if (td is null) return;
        if (_pos < 0) _pos = Lower(td, fromUs);
        var th = Pct / 100.0;
        while (_pos < td.Count && td.TimeUs[_pos] <= toUs)
        {
            var i = _pos++;
            long t = td.TimeUs[i]; _lastUs = t;
            var v = (int)td.Volume[i]; var sv = td.Aggressor[i] == TickDay.AggrBuy ? v : td.Aggressor[i] == TickDay.AggrSell ? -v : 0;
            if (sv != 0) { _q.Enqueue((t, sv)); if (sv > 0) _buy += sv; else _sell -= sv; }
            while (_q.Count > 0 && t - _q.Peek().T > 10_000_000L) { var o = _q.Dequeue(); if (o.Sv > 0) _buy -= o.Sv; else _sell += o.Sv; }
            var px = td.Price[i];
            var m = (int)((((t / 1_000_000L + etOffsetSec) / 60) % 1440 + 1440) % 1440);
            foreach (var f in Flips)
            {
                if (f.Done) continue;
                f.Last = px;
                if (!f.In) { f.In = true; f.Entry = px; f.EntryUs = t; continue; }
                var x = (px - f.Entry) * f.Dir; var end = t - f.EntryUs >= 3_600_000_000L || (m >= 960 && m < 1080);
                if (x <= f.Stop || end) { f.Done = true; f.Exit = px; f.ExitUs = t; f.Pts = x - 1; }
                else if (x > f.Best) { f.Best = x; if (x >= 20) f.Stop = Math.Max(f.Stop, x - 20); }
            }
            double tot = _buy + _sell;
            if (tot < Min || tot <= 0 || (m >= 950 && m < 1100)) continue;
            var up = _buy / tot; var c = up >= th ? 1 : up <= 1 - th ? -1 : 0;
            if (c == 0 || c == _state) continue;
            var first = _state == 0; _state = c;
            if (!first && m >= EntryFrom && m < EntryTo) Flips.Add(new FlowFlip { TimeUs = t, Dir = c, Pct = (int)Math.Round(100 * (c == 1 ? up : 1 - up)), Cts = (int)Math.Round(tot) });
        }
    }
}
