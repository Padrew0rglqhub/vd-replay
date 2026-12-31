using System.Text.Json;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Rejestr wskaźników i stan legendy (e4o): dodaj / usuń / ukryj / zwiń, zapis w sesji i wczytanie starych sesji.</summary>
public class IndicatorRegistryTests
{
    [Fact]
    public void Rejestr_ma_szesc_wbudowanych_z_unikalnymi_id()
    {
        var all = IndicatorRegistry.All;
        Assert.Equal(["volume", "delta", "cvd", "heatmap", "profilelevels", "flowmap"], all.Select(d => d.Id));
        Assert.Equal(IndicatorPlacement.Main, IndicatorRegistry.Find("heatmap")!.Placement);
        Assert.All(all, d => Assert.True(d.BuiltIn));
        Assert.Equal(all.Count, all.Select(d => d.Id).Distinct().Count());
        Assert.Equal(IndicatorPlacement.Main, IndicatorRegistry.Find("volume")!.Placement);
        Assert.Equal(IndicatorPlacement.Pane, IndicatorRegistry.Find("cvd")!.Placement);
        Assert.Null(IndicatorRegistry.Find("rsi"));
    }

    [Fact]
    public void Wyszukiwanie_po_nazwie_i_opisie_bez_wielkosci_liter()
    {
        Assert.Equal(6, IndicatorRegistry.Search("").Count);
        Assert.Equal(6, IndicatorRegistry.Search("   ").Count);
        Assert.Equal(["heatmap"], IndicatorRegistry.Search("order book").Select(d => d.Id));
        Assert.Equal(["delta", "cvd", "flowmap"], IndicatorRegistry.Search("DELTA").Select(d => d.Id));
        Assert.Equal(["cvd"], IndicatorRegistry.Search("cum del").Select(d => d.Id));
        Assert.Equal(["cvd"], IndicatorRegistry.Search("rth").Select(d => d.Id));   // z opisu
        Assert.Empty(IndicatorRegistry.Search("rsi"));
    }

    [Fact]
    public void Dodanie_nie_dubluje_a_usuniecie_zdejmuje_tez_ukrycie()
    {
        var s = new IndicatorSettings();
        Assert.Empty(IndicatorRegistry.Added(s));
        Assert.True(s.Add("cvd"));
        Assert.True(s.Add("cvd"));
        Assert.True(s.Cvd);
        Assert.Equal(["cvd"], IndicatorRegistry.Added(s).Select(d => d.Id));
        Assert.False(s.Add("rsi"));

        s.SetHidden("cvd", true);
        Assert.True(s.IsAdded("cvd")); Assert.True(s.IsHidden("cvd")); Assert.False(s.IsShown("cvd"));
        s.SetHidden("cvd", true);
        Assert.Single(s.Hidden);

        s.Remove("cvd");
        Assert.False(s.Cvd); Assert.Empty(s.Hidden);
        s.Add("cvd");
        Assert.True(s.IsShown("cvd"));   // ponownie dodany jest widoczny
    }

    [Fact]
    public void Usuniecie_zostawia_ustawienia_wskaznika()
    {
        var s = new IndicatorSettings { Cvd = true, Reset = CvdReset.RthOpen, CvdMa = true, CvdMaPeriod = 30 };
        s.Remove("cvd"); s.Add("cvd");
        Assert.Equal(CvdReset.RthOpen, s.Reset); Assert.True(s.CvdMa); Assert.Equal(30, s.CvdMaPeriod);
    }

    [Fact]
    public void Tytul_w_legendzie_z_parametrami()
    {
        var s = new IndicatorSettings { Cvd = true };
        var cvd = IndicatorRegistry.Find("cvd")!;
        Assert.Equal("Cumulative delta Day", IndicatorRegistry.Title(cvd, s));
        s.Reset = CvdReset.RthOpen; s.CvdMa = true; s.CvdMaPeriod = 20;
        Assert.Equal("Cumulative delta RTH MA20", IndicatorRegistry.Title(cvd, s));
        Assert.Equal("Volume", IndicatorRegistry.Title(IndicatorRegistry.Find("volume")!, s));
    }

    [Fact]
    public void Zwiniecie_i_ukrycie_zapisuja_sie_w_sesji()
    {
        var spec = ChartSpec.Of("NQ", "5m", "ETH");
        var ind = new IndicatorSettings { Volume = true, Delta = true, LegendCollapsed = true };
        ind.SetHidden("delta", true);
        Assert.True(ind.HasState);
        spec.Indicators = ind.Clone();
        var back = JsonSerializer.Deserialize<ChartSpec>(JsonSerializer.Serialize(spec))!;
        back.Indicators!.Normalize();
        Assert.True(back.Indicators.LegendCollapsed);
        Assert.Equal(["delta"], back.Indicators.Hidden);
        Assert.True(back.Indicators.IsShown("volume"));
        Assert.False(back.Indicators.IsShown("delta"));

        // Clone nie dzieli listy ukrytych z oryginałem
        var c = ind.Clone(); c.SetHidden("volume", true);
        Assert.False(ind.IsHidden("volume"));
    }

    [Fact]
    public void Stara_sesja_bez_nowych_pol_wczytuje_sie_bez_zmian()
    {
        var old = JsonSerializer.Deserialize<IndicatorSettings>("""{"Delta":true,"Cvd":true,"Volume":true,"CvdMa":true,"CvdMaPeriod":34,"Reset":1,"DeltaHeight":120}""")!;
        old.Normalize();
        Assert.Equal(["volume", "delta", "cvd"], IndicatorRegistry.Added(old).Select(d => d.Id));
        Assert.Empty(old.Hidden);
        Assert.False(old.LegendCollapsed);
        Assert.True(old.CvdMa); Assert.Equal(34, old.CvdMaPeriod); Assert.Equal(CvdReset.RthOpen, old.Reset); Assert.Equal(120, old.DeltaHeight);
        Assert.All(IndicatorRegistry.Added(old), d => Assert.True(old.IsShown(d.Id)));

        // "Hidden": null albo nieznane identyfikatory (przyszłe własne wskaźniki) nie psują wczytania; duplikaty znikają
        var odd = JsonSerializer.Deserialize<IndicatorSettings>("""{"Cvd":true,"Hidden":null}""")!; odd.Normalize();
        Assert.Empty(odd.Hidden);
        var fut = JsonSerializer.Deserialize<IndicatorSettings>("""{"Cvd":true,"Hidden":["cvd","my-rsi","cvd"]}""")!; fut.Normalize();
        Assert.Equal(["cvd", "my-rsi"], fut.Hidden);
        Assert.False(fut.IsShown("my-rsi"));

        Assert.False(new IndicatorSettings().HasState);   // pusty = w sesji null, jak dotąd
    }
}
