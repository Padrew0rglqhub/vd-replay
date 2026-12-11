using VdReplay.Core.OrderFlow;
using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

/// <summary>History globalne: jedne wartości dla wszystkich wykresów i sesji, zapisywane w settings.json.</summary>
public class HistoryGlobalsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdr-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static (FootprintSettings fp, VaSettings va, IndicatorSettings ind) Chart()
    {
        var fp = new FootprintSettings(); var va = new VaSettings(); var ind = new IndicatorSettings();
        return (fp, va, ind);
    }

    [Fact]
    public void Migration_Takes_Values_From_The_Given_Chart_Once()
    {
        var (fp, va, ind) = Chart();
        fp.History = HistorySpan.Hours(9); va.Steps[2].History = HistorySpan.Weeks(3); va.Vwaps[4].History = HistorySpan.Unlimited();
        va.Power[1].History = HistorySpan.Days(5); va.TimeStats.History = HistorySpan.Hours(7); va.TimeHist.History = HistorySpan.Months(2); ind.History = HistorySpan.Days(3);
        var g = HistoryGlobals.From(fp, va, ind);
        Assert.Equal("9 hours", g.Cluster.Label); Assert.Equal("3 weeks", g.Step[2].Label); Assert.Equal("All", g.Vwap[4].Label);
        Assert.Equal("5 days", g.Power[1].Label); Assert.Equal("7 hours", g.TimeStats.Label); Assert.Equal("2 months", g.TimeHist.Label); Assert.Equal("3 days", g.Delta.Label);
        Assert.Equal("1 month", g.Step[0].Label);       // reszta: wartości tego wykresu (tu: domyślne)
        // niezależne kopie — późniejsza zmiana wykresu nie rusza globalnych
        fp.History.Value = 1; Assert.Equal(9, g.Cluster.Value);
    }

    [Fact]
    public void Bind_Shares_One_Object_So_A_Change_In_One_Chart_Shows_In_All_And_Overrides_Old_Local_Values()
    {
        var g = new HistoryGlobals();
        var (fp1, va1, ind1) = Chart(); var (fp2, va2, ind2) = Chart();
        va2.Power[0].History = HistorySpan.Weeks(2); fp2.History = HistorySpan.Unlimited();      // stare, per-wykresowe
        g.Bind(fp1, va1, ind1); g.Bind(fp2, va2, ind2);
        Assert.Equal("1 day", va2.Power[0].History.Label);          // stara wartość zignorowana
        Assert.Equal("4 hours", fp2.History.Label);
        va1.Power[0].History.Value = 3; va1.Power[0].History.Unit = HistoryUnit.Days;      // zmiana w „oknie ustawień” wykresu 1
        fp1.History.All = true; ind1.History.Value = 2;
        Assert.Equal("3 days", va2.Power[0].History.Label);
        Assert.True(fp2.History.All); Assert.Equal(2, ind2.History.Value);
        Assert.Equal("3 days", g.Power[0].Label);
        // inne instancje tego samego narzędzia są niezależne
        Assert.Equal("1 day", va1.Power[1].History.Label);
    }

    [Fact]
    public void Survive_Restart_And_Session_Change_Through_Settings_File()
    {
        var store = new SettingsStore(_dir);
        var settings = new AppSettings();
        var (fp, va, ind) = Chart();
        settings.History = HistoryGlobals.From(fp, va, ind);
        settings.History.Bind(fp, va, ind);
        va.Steps[0].History.Value = 6; va.Steps[0].History.Unit = HistoryUnit.Hours; ind.History.All = true;
        store.Save(settings);

        var loaded = new SettingsStore(_dir).Load();
        Assert.NotNull(loaded.History);
        Assert.Equal("6 hours", loaded.History!.Step[0].Label);
        Assert.True(loaded.History.Delta.All);
        // „inna sesja” = nowe obiekty narzędzi z innymi (starymi) wartościami; po podpięciu obowiązują globalne
        var (fp2, va2, ind2) = Chart();
        va2.Steps[0].History = HistorySpan.Days(40); ind2.History = HistorySpan.Hours(1);
        loaded.History.Bind(fp2, va2, ind2);
        Assert.Equal("6 hours", va2.Steps[0].History.Label); Assert.True(ind2.History.All);
    }

    [Fact]
    public void Old_Settings_File_Without_History_Loads_As_Null_And_Broken_Arrays_Are_Repaired()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ \"WindowWidth\": 900 }");
        Assert.Null(new SettingsStore(_dir).Load().History);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ \"History\": { \"Cluster\": { \"Value\": 12, \"Unit\": 0 }, \"Step\": [ { \"Value\": 2, \"Unit\": 3 } ] } }");
        var h = new SettingsStore(_dir).Load().History!;
        Assert.Equal("12 hours", h.Cluster.Label);
        Assert.Equal(5, h.Step.Length); Assert.Equal("2 months", h.Step[0].Label); Assert.Equal("1 month", h.Step[4].Label);
        Assert.Equal(5, h.Power.Length); Assert.Equal("1 day", h.TimeStats.Label);
    }

    [Fact]
    public void Signature_Changes_With_Any_Value()
    {
        var g = new HistoryGlobals(); var s0 = g.Signature();
        g.Vwap[3].Value = 2; Assert.NotEqual(s0, g.Signature());
        var s1 = g.Signature(); g.Cluster.All = true; Assert.NotEqual(s1, g.Signature());
    }
}
