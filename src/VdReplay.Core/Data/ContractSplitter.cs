namespace VdReplay.Core.Data;

/// <summary>
/// ES w tygodniach rolowania miesza w jednym pliku dwa kontrakty. Na dzień: jeśli skoków tick-do-ticka
/// większych niż próg jest więcej niż <see cref="MixedMinJumps"/>, każdy taki skok przełącza „tor” (0↔1)
/// (porównanie zawsze z POPRZEDNIM tickiem), a z dnia zostaje tor o większym wolumenie.
/// </summary>
public static class ContractSplitter
{
    public const int MixedMinJumps = 1;

    public static TickDay Filter(TickDay d, double threshold)
    {
        var n = d.Count;
        if (n < 2) return d;
        var jumps = 0;
        for (var i = 1; i < n; i++) if (Math.Abs(d.Price[i] - d.Price[i - 1]) > threshold) jumps++;
        if (jumps <= MixedMinJumps) return d;

        var track = new byte[n];
        for (var i = 1; i < n; i++)
        {
            var jump = Math.Abs(d.Price[i] - d.Price[i - 1]) > threshold;
            track[i] = jump ? (byte)(1 - track[i - 1]) : track[i - 1];
        }
        long v0 = 0, v1 = 0;
        for (var i = 0; i < n; i++) { if (track[i] == 0) v0 += d.Volume[i]; else v1 += d.Volume[i]; }
        // remis: tor 0 (polars przy remisie bierze pierwszy wiersz po sortowaniu malejącym — tu nieistotne w praktyce)
        byte keep = v1 > v0 ? (byte)1 : (byte)0;

        var kept = 0;
        for (var i = 0; i < n; i++) if (track[i] == keep) kept++;
        var t = new long[kept]; var p = new double[kept]; var v = new long[kept]; var g = new byte[kept];
        var k = 0;
        for (var i = 0; i < n; i++)
        {
            if (track[i] != keep) continue;
            t[k] = d.TimeUs[i]; p[k] = d.Price[i]; v[k] = d.Volume[i]; g[k] = d.Aggressor[i]; k++;
        }
        return new TickDay(t, p, v, g, kept);
    }
}
