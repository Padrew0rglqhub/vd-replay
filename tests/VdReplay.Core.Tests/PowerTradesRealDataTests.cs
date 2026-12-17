using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using Xunit.Abstractions;

namespace VdReplay.Core.Tests;

/// <summary>Pomiar Big trades na prawdziwych tickach (bez archiwum test jest pomijany po cichu).</summary>
public class PowerTradesRealDataTests(ITestOutputHelper output)
{
    [Fact]
    public void London_Session_Zone_Count_With_Reference_Settings()
    {
        var inst = Instrument.ByUiName("NQ");
        var file = Path.Combine("", "tiki", inst.DataName, "2026-08-21.parquet");
        if (!File.Exists(file)) { output.WriteLine("pominięto: brak archiwum"); return; }
        var td = TickFiles.Read(inst, file);
        var s = new PowerTradeSettings { TotalVolume = 300, IntervalSec = 5, BasisSec = 300, MinTrade = 1, MaxTrade = 100_001, MaxZoneTicks = 100_000, MinZoneTicks = 5, FilterDelta = 60, FilterBasis = 0 };
        long Us(int h) => new DateTimeOffset(2026, 8, 21, h, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() * 1_000_000L;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var zs = PowerTrades.Detect(td, Us(7), Us(13), s, inst.TickSize);
        output.WriteLine($"strefy 07-13 UTC: {zs.Count}, min {zs.Min(z => z.Volume)}, max {zs.Max(z => z.Volume)}, mediana {zs.OrderBy(z => z.Volume).ElementAt(zs.Count / 2).Volume}, {sw.ElapsedMilliseconds} ms");
        output.WriteLine("nakładki czasu: " + zs.Zip(zs.Skip(1)).Count(p => p.Second.StartUs <= p.First.EndUs));
    }
}
