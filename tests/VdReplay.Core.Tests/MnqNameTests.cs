using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>Wbudowany Nasdaq nazywa się MNQ (jak dane); stare zapisy z „NQ” wczytują się jako MNQ, a własny instrument „NQ” usera ma pierwszeństwo.</summary>
[Collection("instruments")]
public class MnqNameTests
{
    [Fact]
    public void Builtin_Nasdaq_Is_Called_Mnq_And_Reads_The_Mnq_Folder()
    {
        Assert.Equal("MNQ", Instrument.Nq.UiName);
        Assert.Equal("MNQ", Instrument.Nq.DataName);
        Assert.Equal("MNQ", Instrument.All[0].UiName);
    }

    [Fact]
    public void Old_Name_Nq_Is_An_Alias_Of_Mnq_And_Unknown_Falls_Back_To_It()
    {
        Assert.Same(Instrument.Nq, Instrument.Find("NQ"));
        Assert.Same(Instrument.Nq, Instrument.Find(" nq "));
        Assert.Same(Instrument.Nq, Instrument.ByUiName("NQ"));
        Assert.Same(Instrument.Nq, Instrument.ByUiName("nonsense"));
        Assert.Null(Instrument.Find("nonsense"));
        Assert.Equal("MNQ", Instrument.Canonical("NQ"));
        Assert.Equal("ES", Instrument.Canonical("ES"));
    }

    [Fact]
    public void A_User_Instrument_Named_Nq_Wins_Over_The_Alias()
    {
        try
        {
            Instrument.SetUser([new Instrument("NQ", "NQ", new(9, 30, 0), new(16, 0, 0)) { IsUser = true }]);
            Assert.True(Instrument.Find("NQ")!.IsUser);
            Assert.Equal("NQ", Instrument.Canonical("NQ"));
            Assert.Equal("MNQ", Instrument.ByUiName("MNQ").UiName);
        }
        finally { Instrument.SetUser([]); }
    }

    [Fact]
    public void Saved_Layout_With_Nq_Opens_As_Mnq()
    {
        var st = new ChartLayoutState { Layout = "2h", Charts = [ChartSpec.Of("NQ", "5m", "ETH", 0), ChartSpec.Of("ES", "5m", "ETH", 1)] };
        st.Normalize();
        Assert.Equal(["MNQ", "ES"], st.Charts.Select(c => c.Symbol));
    }

    [Fact]
    public void Old_Drawings_Under_Nq_Move_To_Mnq()
    {
        var set = new DrawingSet();
        set.BySymbol["NQ"] = [new DrawingObject { Tool = DrawingTools.HLine, Points = [new DrawPoint(1, 20000)] }];
        set.Normalize();
        Assert.Single(set.For("MNQ"));
        Assert.False(set.BySymbol.ContainsKey("NQ"));
    }

    [Fact]
    public void Underlying_Nq_Still_Finds_The_Micro_And_Full_Contracts()
    {
        Assert.Equal("MNQ", Contracts.DefaultFor("NQ"));
        Assert.Equal(["MNQ", "NQ"], Contracts.ForUnderlying("NQ").Select(c => c.Symbol));
        Assert.Equal(["MNQ", "NQ"], Contracts.ForUnderlying("MNQ").Select(c => c.Symbol));
    }
}
