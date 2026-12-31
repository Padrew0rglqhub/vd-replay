using System.Text.Json;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Profile levels i Flow map przeniesione z paska Volume Analysis (VaSettings) do wskaźników: stare zapisy wczytują się i ustawienia przechodzą.</summary>
public class LegacyToolMigrationTests
{
    private const string OldLayout = """
    {"Layout":"1","Charts":[{"Symbol":"MNQ","Interval":"1m","Mode":"ETH","Va":{
      "Bubbles":{"Enabled":false},
      "Levels":{"Enabled":true,"RowTicks":7,"CompositeDays":4,"CustomName":"Asia"},
      "Flow":{"Enabled":true,"MinStars":2,"OutlierMult":3.5,"TapeSound":true}}}]}
    """;

    [Fact]
    public void Stary_zapis_z_Levels_i_Flow_w_Va_wczytuje_sie_i_przenosi_do_wskaznikow()
    {
        var st = JsonSerializer.Deserialize<ChartLayoutState>(OldLayout)!;
        st.Normalize();
        var c = st.Charts[0];
        Assert.NotNull(c.Indicators);
        Assert.True(c.Indicators!.IsAdded(IndicatorRegistry.ProfileLevels));
        Assert.True(c.Indicators.IsAdded(IndicatorRegistry.FlowMap));
        Assert.Equal((7, 4, "Asia"), (c.Indicators.ProfileLevels.RowTicks, c.Indicators.ProfileLevels.CompositeDays, c.Indicators.ProfileLevels.CustomName));
        Assert.Equal((2, 3.5, true), (c.Indicators.FlowMap.MinStars, c.Indicators.FlowMap.OutlierMult, c.Indicators.FlowMap.TapeSound));
        Assert.True(c.Indicators.NeedsLevels);
        // stare pola zniknęły z Va, więc przy zapisie nie wracają
        Assert.Null(c.Va!.LegacyLevels); Assert.Null(c.Va.LegacyFlow);
        Assert.DoesNotContain("\"Levels\"", JsonSerializer.Serialize(c.Va));
        Assert.DoesNotContain("\"Flow\"", JsonSerializer.Serialize(c.Va));
    }

    [Fact]
    public void Migracja_jest_idempotentna_i_zapis_odczyt_zachowuje_wskazniki()
    {
        var st = JsonSerializer.Deserialize<ChartLayoutState>(OldLayout)!;
        st.Normalize(); st.Charts[0].MigrateLegacy();
        var back = JsonSerializer.Deserialize<ChartLayoutState>(JsonSerializer.Serialize(st))!;
        back.Normalize();
        var ind = back.Charts[0].Indicators!;
        Assert.True(ind.ProfileLevels.Enabled && ind.FlowMap.Enabled);
        Assert.Equal(7, ind.ProfileLevels.RowTicks);
    }

    [Fact]
    public void Stary_zapis_bez_Levels_i_Flow_oraz_wylaczone_narzedzia_nie_dodaja_wskaznikow()
    {
        var st = JsonSerializer.Deserialize<ChartLayoutState>("""{"Layout":"1","Charts":[{"Symbol":"MNQ","Interval":"5m","Mode":"ETH","Va":{"Bubbles":{"Enabled":true}}}]}""")!;
        st.Normalize();
        Assert.False(st.Charts[0].Indicators?.NeedsLevels ?? false);
        var off = JsonSerializer.Deserialize<ChartLayoutState>("""{"Layout":"1","Charts":[{"Symbol":"MNQ","Interval":"5m","Mode":"ETH","Va":{"Levels":{"Enabled":false},"Flow":{"Enabled":false}}}]}""")!;
        off.Normalize();
        Assert.False(off.Charts[0].Indicators!.IsAdded(IndicatorRegistry.ProfileLevels));
        Assert.False(off.Charts[0].Indicators!.HasState);   // nic nie trafia do zapisu, dopóki nie dodano
    }

    [Fact]
    public void Nowy_wskaznik_dodaje_sie_i_usuwa_bez_gubienia_ustawien()
    {
        var s = new IndicatorSettings();
        Assert.True(s.Add(IndicatorRegistry.FlowMap));
        s.FlowMap.MinStars = 3;
        s.Remove(IndicatorRegistry.FlowMap);
        Assert.False(s.IsAdded(IndicatorRegistry.FlowMap));
        Assert.Equal(3, s.FlowMap.MinStars);
        var c = s.Clone(); c.FlowMap.MinStars = 1;
        Assert.Equal(3, s.FlowMap.MinStars);
    }
}
