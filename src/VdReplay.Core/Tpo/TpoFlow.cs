using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tpo;

/// <summary>
/// Dane order flow profilu TPO (§7.1.4 TPOChartItemVolumeInfo): wolumen / delta (z agresora) / transakcje — razem, per wiersz ceny TPO i per świeca —
/// oraz profil wolumenu wg wybranego pola z POC i Value Area (logika <see cref="VolumeProfile.Mark"/>, ta sama co profile Volume Analysis wykresu).
/// Wiersze w poziomach kroku TPO (cena ticka zaokrąglona do kroku jak litery), więc histogram i kolorowanie leżą dokładnie na wierszach liter.
/// </summary>
public sealed class TpoFlow
{
    private static int _stamps;

    /// <summary>Numer egzemplarza (klucz pamięci podręcznej rysunku profilu).</summary>
    public int Stamp { get; } = Interlocked.Increment(ref _stamps);
    /// <summary>true = są dane ticków dla profilu (false: brak archiwum ticków albo dzień jeszcze się liczy).</summary>
    public bool Loaded;
    public long Volume, Delta, Trades, VaVolume;
    /// <summary>Poziom TPO pierwszego elementu tablic wierszy.</summary>
    public int RowMin;
    public long[] RowVolume = [], RowDelta = [], RowTrades = [];
    /// <summary>Wartość wiersza wg pola profilu wolumenu (Volume, Buy, Sell, Delta, Trades).</summary>
    public double[] RowValue = [];
    public double MaxAbs;
    public long[] BarVolume = [], BarDelta = [], BarTrades = [];
    public bool HasVa;
    public int PocLvl, VahLvl, ValLvl;

    public int RowIndex(int lvl) => lvl - RowMin;
    public bool HasRow(int lvl) => lvl >= RowMin && lvl < RowMin + RowVolume.Length;

    /// <summary>
    /// Buduje dane profilu z footprintu zakresu czasu profilu (<paramref name="range"/>, poziomy ticka) i footprintu jego świec (<paramref name="bars"/>, element i = świeca i profilu).
    /// </summary>
    public static TpoFlow Build(TpoProfile p, FootprintBar? range, IReadOnlyList<FootprintBar?>? bars, VaField field, int vaPercent)
    {
        var f = new TpoFlow { Loaded = range is not null };
        f.BarVolume = new long[p.Bars]; f.BarDelta = new long[p.Bars]; f.BarTrades = new long[p.Bars];
        if (bars is not null)
            for (var i = 0; i < Math.Min(p.Bars, bars.Count); i++)
                if (bars[i] is { } b) { f.BarVolume[i] = b.Volume; f.BarDelta[i] = b.Delta; f.BarTrades[i] = b.Trades; }
        if (range is null || range.Levels.Length == 0) { f.Loaded = range is not null; return f; }
        var tick = p.Tick; var inc = p.Inc;
        int lo = int.MaxValue, hi = int.MinValue;
        foreach (var l in range.Levels) { var lv = TpoProfile.Level(l.Idx * tick, inc); lo = Math.Min(lo, lv); hi = Math.Max(hi, lv); }
        var n = hi - lo + 1;
        f.RowMin = lo;
        f.RowVolume = new long[n]; f.RowDelta = new long[n]; f.RowTrades = new long[n]; f.RowValue = new double[n];
        foreach (var l in range.Levels)
        {
            var r = TpoProfile.Level(l.Idx * tick, inc) - lo;
            f.RowVolume[r] += l.Volume; f.RowDelta[r] += l.Delta; f.RowTrades[r] += l.Trades; f.RowValue[r] += VolumeProfile.Of(field, l);
        }
        f.Volume = range.Volume; f.Delta = range.Delta; f.Trades = range.Trades;
        // POC i Value Area profilu wolumenu — wiersze z danymi, rosnąco po cenie
        var idx = new List<int>(); var val = new List<double>();
        for (var r = 0; r < n; r++) if (f.RowVolume[r] != 0 || f.RowValue[r] != 0) { idx.Add(lo + r); val.Add(f.RowValue[r]); f.MaxAbs = Math.Max(f.MaxAbs, Math.Abs(f.RowValue[r])); }
        if (idx.Count > 0)
        {
            var pd = new ProfileData { Idx = [.. idx], Value = [.. val] };
            VolumeProfile.Mark(pd, field, vaPercent);
            f.HasVa = pd.Poc >= 0;
            f.PocLvl = pd.Idx[pd.Poc]; f.ValLvl = pd.Idx[pd.Val]; f.VahLvl = pd.Idx[pd.Vah];
            for (var r = 0; r < n; r++) if (lo + r >= f.ValLvl && lo + r <= f.VahLvl) f.VaVolume += f.RowVolume[r];
        }
        return f;
    }

    /// <summary>Wartość do kolorowania Delta*/Volume* (§7.1.9): świeca litery, wiersz ceny albo cały profil (min/max profilu podaje widok).</summary>
    public TpoFlowValue Value(TpoColoring mode, int lvl, int bar, double profileMin = 0, double profileMax = 0)
    {
        if (!Loaded) return new TpoFlowValue(false, 0, 0, 0);
        switch (mode)
        {
            case TpoColoring.DeltaBars: return MinMax(BarDelta, bar);
            case TpoColoring.VolumeBars: return MinMax(BarVolume, bar);
            case TpoColoring.DeltaPrice: return HasRow(lvl) ? MinMax(RowDelta, RowIndex(lvl)) : new TpoFlowValue(true, 0, 0, 0);
            case TpoColoring.VolumePrice: return HasRow(lvl) ? MinMax(RowVolume, RowIndex(lvl)) : new TpoFlowValue(true, 0, 0, 0);
            case TpoColoring.DeltaProfile: return new TpoFlowValue(true, Delta, profileMin, profileMax);
            case TpoColoring.VolumeProfile: return new TpoFlowValue(true, Volume, profileMin, profileMax);
            default: return default;
        }
    }

    private readonly Dictionary<long[], (long Min, long Max)> _mm = [];

    private TpoFlowValue MinMax(long[] a, int i)
    {
        if (i < 0 || i >= a.Length) return new TpoFlowValue(true, 0, 0, 0);
        if (!_mm.TryGetValue(a, out var mm)) { mm = a.Length == 0 ? (0, 0) : (a.Min(), a.Max()); _mm[a] = mm; }
        return new TpoFlowValue(true, a[i], mm.Min, mm.Max);
    }
}
