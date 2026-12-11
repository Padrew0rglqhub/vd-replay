namespace VdReplay.Core.OrderFlow;

/// <summary>Co liczy profil (pole z listy „Data type”): wolumen, kupno, sprzedaż, delta, transakcje; BuySell = wolumen z podziałem na agresora.</summary>
public enum VaField { Volume, BuyVolume, SellVolume, Delta, Trades, BuySell }

/// <summary>Profil wolumenu: wiersze rosnąco po cenie (Idx = cena / tick, przy kroku &gt; 1 dolny indeks grupy), wartość wg pola, POC i Value Area.</summary>
public sealed class ProfileData
{
    public int Step = 1;
    public int[] Idx = [];
    public double[] Value = [];
    public int[] Buy = [], Sell = [];
    /// <summary>Pozycje w tablicach: POC, dolna i górna granica Value Area; -1 = brak.</summary>
    public int Poc = -1, Val = -1, Vah = -1;
    public double MaxAbs;
    public int Count => Idx.Length;
}

/// <summary>Liczenie profilu z poziomów footprintu.</summary>
public static class VolumeProfile
{
    public static double Of(VaField f, in FpLevel l) => f switch
    {
        VaField.BuyVolume => l.Buy, VaField.SellVolume => l.Sell, VaField.Delta => l.Delta, VaField.Trades => l.Trades, _ => l.Volume,
    };

    public static ProfileData Build(FootprintBar bar, VaField field, int step, int vaPercent)
    {
        step = Math.Max(1, step);
        var b = step > 1 ? bar.Rebin(step) : bar;
        var n = b.Levels.Length;
        var p = new ProfileData { Step = Math.Max(step, b.Step), Idx = new int[n], Value = new double[n], Buy = new int[n], Sell = new int[n] };
        for (var i = 0; i < n; i++)
        {
            ref readonly var l = ref b.Levels[i];
            p.Idx[i] = l.Idx; p.Value[i] = Of(field, l); p.Buy[i] = l.Buy; p.Sell[i] = l.Sell;
            var a = Math.Abs(p.Value[i]); if (a > p.MaxAbs) p.MaxAbs = a;
        }
        Mark(p, field, vaPercent);
        return p;
    }

    /// <summary>POC i Value Area. Baza celu: dla delty suma modułów, dla pozostałych suma wartości.</summary>
    public static void Mark(ProfileData p, VaField field, int vaPercent)
    {
        var n = p.Count;
        if (n == 0) return;
        var poc = 0; double best = -1, total = 0;
        for (var i = 0; i < n; i++)
        {
            var a = Math.Abs(p.Value[i]); total += a;
            if (a > best) { best = a; poc = i; }      // ściśle większa: remis zostaje przy niższym poziomie
        }
        p.Poc = poc;
        var target = total * Math.Clamp(vaPercent, 1, 100) / 100.0;
        int lo = poc, hi = poc; var acc = Math.Abs(p.Value[poc]);
        while (acc < target && (lo > 0 || hi < n - 1))
        {
            var below = lo > 0 ? Math.Abs(p.Value[lo - 1]) : -1;
            var above = hi < n - 1 ? Math.Abs(p.Value[hi + 1]) : -1;
            if (below >= above) { lo--; acc += below; } else { hi++; acc += above; }   // remis: dolny
        }
        p.Val = lo; p.Vah = hi;
    }
}
