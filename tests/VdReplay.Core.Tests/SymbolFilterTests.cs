using VdReplay.Core.Symbols;

namespace VdReplay.Core.Tests;

public class SymbolFilterTests
{
    private static readonly IReadOnlyList<SymbolItem> All = SymbolCatalog.Default;

    [Fact]
    public void DefaultCatalog_HasNqEsMgc_WithoutPrices()
    {
        Assert.Equal(["MNQ", "ES", "MGC"], All.Select(s => s.Name));
        Assert.All(All, s => Assert.Equal("—", s.Price));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyQuery_ReturnsEverything(string? q) => Assert.Equal(3, SymbolFilter.Apply(All, q).Count);

    [Fact]
    public void Query_IsCaseInsensitive_AndTrimmed() =>
        Assert.Equal(["MNQ"], SymbolFilter.Apply(All, "  nq ").Select(s => s.Name));

    [Fact]
    public void Query_MatchesDescription() =>
        Assert.Equal(["MGC"], SymbolFilter.Apply(All, "gold").Select(s => s.Name));

    [Fact]
    public void Query_WithNoMatch_ReturnsEmpty() => Assert.Empty(SymbolFilter.Apply(All, "zzz"));

    [Fact]
    public void Query_PartialName_Matches() =>
        Assert.Equal(["MGC"], SymbolFilter.Apply(All, "mg").Select(s => s.Name));
}
