using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

public class FootprintSettingsTests
{
    [Fact]
    public void Defaults_Match_The_Qt_Defaults_From_The_Brief()
    {
        var s = new FootprintSettings();
        Assert.False(s.Enabled);
        Assert.True(s.LeftOn && s.RightOn);
        Assert.Equal(FpField.SellVolume, s.Left); Assert.Equal(FpField.BuyVolume, s.Right);   // #1: Sell (Bid) | Buy (Ask)
        Assert.True(s.PocOn && s.VaOn); Assert.Equal(70, s.VaPercent);
        Assert.True(s.ImbalanceOn); Assert.Equal(new[] { (1, 300) }, s.ImbalanceTiers);       // próg 3× włączony, 6× i 9× wyłączone
        Assert.True(s.StackedOn); Assert.Equal(3, s.StackedCount);
        Assert.Equal(1, s.CustomStep);
    }

    [Fact]
    public void Settings_Survive_Settings_File_Round_Trip_Per_Chart_And_Old_Files_Still_Load()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-fps-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new SettingsStore(dir);
            var st = new ChartLayoutState { Layout = "2h", Charts = [ChartSpec.Of("NQ", "1m", "ETH", 0), ChartSpec.Of("ES", "5m", "ETH", 1)] };
            st.Charts[0].Footprint = new FootprintSettings { Enabled = true, CustomStep = 4, Imb2On = true, Left = FpField.BidAsk, VaPercent = 68 };
            st.Charts[0].VaToolbar = true;
            st.Charts[1].VaToolbar = false;   // domyślnie pasek jest widoczny — wyłączony musi przetrwać zapis
            var a = new AppSettings { Workspace = st, FootprintDefaults = new FootprintSettings { CustomStep = 2 } };
            store.Save(a);
            var b = store.Load();
            var f = b.Workspace!.Charts[0].Footprint!;
            Assert.True(f.Enabled); Assert.Equal(4, f.CustomStep); Assert.True(f.Imb2On); Assert.Equal(FpField.BidAsk, f.Left); Assert.Equal(68, f.VaPercent);
            Assert.Null(b.Workspace.Charts[1].Footprint);
            Assert.True(b.Workspace.Charts[0].VaToolbar); Assert.False(b.Workspace.Charts[1].VaToolbar);
            Assert.Equal(2, b.FootprintDefaults!.CustomStep);

            File.WriteAllText(store.FilePath, "{ \"ChartSymbol\": \"ES\", \"Workspace\": { \"Charts\": [ { \"Symbol\": \"ES\", \"Interval\": \"5m\" } ] } }");   // plik sprzed etapu 4
            var old = store.Load();
            Assert.Null(old.Workspace!.Charts[0].Footprint); Assert.True(old.Workspace.Charts[0].VaToolbar);   // brak pola = domyślnie widoczny pasek
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void ChartSpec_Clone_And_Layout_Clone_Do_Not_Share_Footprint_Settings()
    {
        var spec = ChartSpec.Of("NQ", "1m", "ETH");
        spec.Footprint = new FootprintSettings { CustomStep = 3 };
        var c = spec.Clone();
        c.Footprint!.CustomStep = 9;
        Assert.Equal(3, spec.Footprint.CustomStep);
        var st = new ChartLayoutState { Charts = [spec] };
        var st2 = st.Clone();
        st2.Charts[0].Footprint!.CustomStep = 7;
        Assert.Equal(3, st.Charts[0].Footprint!.CustomStep);
    }

    [Fact]
    public void Normalize_Clamps_Out_Of_Range_Values()
    {
        var s = new FootprintSettings { CustomStep = -5, VaPercent = 400, StackedCount = 0, Imb1 = 5, FilteredValue = -1, Left = (FpField)99 };
        s.Normalize();
        Assert.Equal(1, s.CustomStep); Assert.Equal(100, s.VaPercent); Assert.Equal(2, s.StackedCount);
        Assert.Equal(100, s.Imb1); Assert.Equal(0, s.FilteredValue); Assert.Equal(FpField.SellVolume, s.Left);
    }
}
