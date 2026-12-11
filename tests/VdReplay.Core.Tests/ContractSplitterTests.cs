using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

public class ContractSplitterTests
{
    private static TickDay Day(params (double price, long vol)[] t) =>
        new(t.Select((_, i) => (long)i * 1000).ToArray(), t.Select(x => x.price).ToArray(), t.Select(x => x.vol).ToArray(),
            new byte[t.Length], t.Length);

    [Fact]
    public void SingleGenuineJump_LeavesDayUntouched()
    {
        var d = Day((5000, 1), (5001, 1), (5040, 1), (5041, 1)); // jeden skok > 30 (np. luka po newsie)
        Assert.Same(d, ContractSplitter.Filter(d, 30));
    }

    [Fact]
    public void MixedContracts_KeepsTrackWithLargerVolume()
    {
        // front ~5000 (duży wolumen) przeplatany z back ~4940 (mały wolumen); każdy skok o ~60 pkt przełącza tor
        var d = Day((5000, 10), (5001, 10), (4940, 1), (4941, 1), (5002, 10), (5003, 10), (4942, 1));
        var r = ContractSplitter.Filter(d, 30);
        Assert.Equal(4, r.Count);
        Assert.All(r.Price.Take(r.Count), p => Assert.True(p > 5000 - 10));
    }

    [Fact]
    public void Switching_ComparesToPreviousTick_NotToTrackLastPrice()
    {
        // tor B (≈4940) dostaje cenę 4975 — różnica względem poprzedniego ticka (5000) to 25 < 30, więc zostaje na torze A
        var d = Day((5000, 10), (4940, 1), (4941, 1), (5000, 10), (4975, 10));
        var r = ContractSplitter.Filter(d, 30);
        Assert.Equal([5000.0, 5000.0, 4975.0], r.Price.Take(r.Count).ToArray());
    }

    [Fact]
    public void StrayBackMonthPrint_PairOfJumps_IsDropped()
    {
        var d = Day((5000, 10), (5001, 10), (4900, 1), (5002, 10), (5003, 10));
        var r = ContractSplitter.Filter(d, 30);
        Assert.Equal([5000.0, 5001.0, 5002.0, 5003.0], r.Price.Take(r.Count).ToArray());
    }
}
