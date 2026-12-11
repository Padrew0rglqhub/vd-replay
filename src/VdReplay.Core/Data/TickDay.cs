namespace VdReplay.Core.Data;

/// <summary>Ticki jednego dnia w tablicach kolumnowych (tylko pierwsze <see cref="Count"/> elementów jest ważne).</summary>
public sealed class TickDay(long[] timeUs, double[] price, long[] volume, byte[] aggressor, int count)
{
    public const byte AggrBuy = 1;   // 'K' — kupno po ask
    public const byte AggrSell = 2;  // 'S' — sprzedaż po bid

    public long[] TimeUs { get; } = timeUs;
    public double[] Price { get; } = price;
    public long[] Volume { get; } = volume;
    public byte[] Aggressor { get; } = aggressor;
    public int Count { get; } = count;

    public static byte MapAggressor(string? s) => s switch { "K" => AggrBuy, "S" => AggrSell, _ => 0 };

    /// <summary>Sortuje stabilnie po czasie, jeśli ticki nie są posortowane (jak polars sort z maintain_order).</summary>
    public TickDay EnsureSorted()
    {
        var sorted = true;
        for (var i = 1; i < Count; i++) if (TimeUs[i] < TimeUs[i - 1]) { sorted = false; break; }
        if (sorted) return this;

        var idx = new int[Count];
        for (var i = 0; i < idx.Length; i++) idx[i] = i;
        var keys = TimeUs;
        Array.Sort(idx, (a, b) => { var c = keys[a].CompareTo(keys[b]); return c != 0 ? c : a.CompareTo(b); });
        var t = new long[Count]; var p = new double[Count]; var v = new long[Count]; var g = new byte[Count];
        for (var i = 0; i < idx.Length; i++) { var j = idx[i]; t[i] = TimeUs[j]; p[i] = Price[j]; v[i] = Volume[j]; g[i] = Aggressor[j]; }
        return new TickDay(t, p, v, g, Count);
    }
}
