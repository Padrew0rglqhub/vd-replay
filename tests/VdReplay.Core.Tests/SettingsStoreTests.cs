using VdReplay.Core.Charting;
using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdr-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var s = new SettingsStore(_dir).Load();
        Assert.Equal(new AppSettings().WindowWidth, s.WindowWidth);
        Assert.False(s.RailCollapsed);
        Assert.Null(s.WindowLeft);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new SettingsStore(_dir);
        store.Save(new AppSettings { WindowLeft = 10, WindowTop = 20, WindowWidth = 1234, WindowHeight = 777, WindowMaximized = true, RailCollapsed = true });
        var s = new SettingsStore(_dir).Load();
        Assert.Equal(10, s.WindowLeft);
        Assert.Equal(20, s.WindowTop);
        Assert.Equal(1234, s.WindowWidth);
        Assert.Equal(777, s.WindowHeight);
        Assert.True(s.WindowMaximized);
        Assert.True(s.RailCollapsed);
    }

    [Fact]
    public void ReplayBarPosition_RoundTrips_AndDefaultsToNull()
    {
        var store = new SettingsStore(_dir);
        Assert.Null(store.Load().ReplayBarX);
        store.Save(new AppSettings { ReplayBarX = 0.25, ReplayBarY = 0.8 });
        var s = new SettingsStore(_dir).Load();
        Assert.Equal(0.25, s.ReplayBarX);
        Assert.Equal(0.8, s.ReplayBarY);
    }

    [Fact]
    public void ReplayBarFloating_RoundTrips_AndDefaultsToDocked()
    {
        var store = new SettingsStore(_dir);
        Assert.False(store.Load().ReplayBarFloating);
        store.Save(new AppSettings { ReplayBarFloating = true });
        Assert.True(new SettingsStore(_dir).Load().ReplayBarFloating);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    public void Load_CorruptFile_ReturnsDefaults(string content)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), content);
        var s = new SettingsStore(_dir).Load();
        Assert.Equal(new AppSettings().WindowWidth, s.WindowWidth);
        Assert.False(s.RailCollapsed);
    }

    [Fact]
    public void Save_CreatesMissingDirectory_AndOverwrites()
    {
        var store = new SettingsStore(_dir);
        store.Save(new AppSettings { RailCollapsed = true });
        store.Save(new AppSettings { RailCollapsed = false });
        Assert.False(store.Load().RailCollapsed);
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void ResolveDataDir_UsesOverride_OrAppData()
    {
        Assert.Equal(Path.GetFullPath(_dir), SettingsStore.ResolveDataDir(_dir));
        Assert.EndsWith("VdReplay", SettingsStore.ResolveDataDir(null));
    }
}

public class ChartSettingsTests
{
    [Fact]
    public void ChartSettings_Default_And_RoundTrip()
    {
        var d = new AppSettings();
        Assert.Equal(("MNQ", "5m", "ETH"), (d.ChartSymbol, d.ChartInterval, d.ChartSession));
        using var t = new TempDir();
        var store = new SettingsStore(t.Path);
        store.Save(new AppSettings { ChartSymbol = "MGC", ChartInterval = "1D", ChartSession = "RTH" });
        var s = store.Load();
        Assert.Equal(("MGC", "1D", "RTH"), (s.ChartSymbol, s.ChartInterval, s.ChartSession));
    }

    [Fact]
    public void Old_Settings_File_Without_Chart_Fields_Loads_With_Defaults()
    {
        using var t = new TempDir();
        File.WriteAllText(Path.Combine(t.Path, "settings.json"), "{ \"WindowWidth\": 1500, \"RailCollapsed\": true }");
        var s = new SettingsStore(t.Path).Load();
        Assert.Equal(1500, s.WindowWidth);
        Assert.Equal("MNQ", s.ChartSymbol);
    }

    [Theory]
    [InlineData("5m", "5m")] [InlineData("1D", "1D")] [InlineData("4h", "4h")] [InlineData("90m", "90m")] [InlineData("2h", "2h")]
    [InlineData("zzz", "5m")] [InlineData(null, "5m")]
    public void Interval_Parse_Falls_Back(string? s, string expected) =>
        Assert.Equal(expected, ChartIntervalExtensions.Parse(s).Label);

    [Fact]
    public void Instrument_Mapping_Ui_To_Archive()
    {
        Assert.Equal("MNQ", Instrument.ByUiName("MNQ").DataName);
        Assert.Equal("ES", Instrument.ByUiName("es").DataName);
        Assert.Equal("MGC", Instrument.ByUiName("MGC").DataName);
        Assert.Equal("MNQ", Instrument.ByUiName("???").UiName);
    }
}
