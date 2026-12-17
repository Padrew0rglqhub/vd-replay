using VdReplay.Core.Data;

namespace VdReplay.Core.Charting;

/// <summary>Agregacja M1 do świec dowolnego interwału (reguły kubełków: patrz <see cref="CandleBuilder"/>).</summary>
public static class Aggregator
{
    public static Candle[] Aggregate(ReadOnlySpan<M1Bar> m1, ChartInterval iv, SessionMode mode, Instrument inst)
    {
        if (iv.IsTickBased) return [];   // świece V/T powstają z ticków (TickCandleBuilder), nie z M1
        var cap = iv == ChartInterval.M1 ? m1.Length : Math.Max(16, m1.Length / Math.Max(1, iv.Minutes / 2));
        var b = new CandleBuilder(iv, mode, inst, cap);
        foreach (ref readonly var m in m1) b.Add(in m);
        return b.ToArray();
    }

    /// <summary>Data dnia handlowego świecy 1D (ETH: dzień kończący się o 17:00 NY, RTH: data NY).</summary>
    public static DateTime TradingDate(long candleTime, SessionMode mode)
    {
        var ny = MarketTime.ToNewYork(candleTime);
        return (mode == SessionMode.Eth ? ny.AddHours(6) : ny).Date;
    }
}
