using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>e7h: nowe ustawienia z okna ustawień — domyślne przy starym pliku, zapis/odczyt, granice.</summary>
public class E7hSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdr-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void OldFile_WithoutNewKeys_GetsDefaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{ "WindowWidth": 1500, "RthSkip": false, "TraderName": "Trader" }""");
        var s = new SettingsStore(_dir).Load();
        Assert.Equal(1500, s.WindowWidth);
        Assert.False(s.RthSkip);
        Assert.Equal("Trader", s.TraderName);
        Assert.False(s.StartWithLastSession);
        Assert.True(s.ConfirmClose);
        Assert.True(s.RememberWindow);
        Assert.Equal(AppSettings.DefaultSnapPx, s.SnapPx);
        Assert.True(s.SnapLayoutsBar);
        Assert.Equal(0, s.DefaultCommission);
        Assert.Equal(0, s.DefaultSlippageTicks);
        Assert.False(s.ConfirmOrders);
    }

    [Fact]
    public void NewKeys_RoundTrip()
    {
        var store = new SettingsStore(_dir);
        store.Save(new AppSettings
        {
            StartWithLastSession = true, ConfirmClose = false, RememberWindow = false, SnapPx = 14, SnapLayoutsBar = false,
            DefaultCommission = 2.04, DefaultSlippageTicks = 1, ConfirmOrders = true,
        });
        var s = new SettingsStore(_dir).Load();
        Assert.True(s.StartWithLastSession);
        Assert.False(s.ConfirmClose);
        Assert.False(s.RememberWindow);
        Assert.Equal(14, s.SnapPx);
        Assert.False(s.SnapLayoutsBar);
        Assert.Equal(2.04, s.DefaultCommission);
        Assert.Equal(1, s.DefaultSlippageTicks);
        Assert.True(s.ConfirmOrders);
    }

    [Fact]
    public void HandEditedFile_OutOfRange_IsClamped()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{ "SnapPx": 500, "DefaultSlippageTicks": -3, "DefaultCommission": -1 }""");
        var s = new SettingsStore(_dir).Load();
        Assert.Equal(AppSettings.MaxSnapPx, s.SnapPx);
        Assert.Equal(0, s.DefaultSlippageTicks);
        Assert.Equal(0, s.DefaultCommission);
    }
}

/// <summary>e7h: menu PPM wykresu — rodzaj zlecenia z ceną kliknięcia (jak w DOM).</summary>
public class E7hChartMenuTests
{
    [Theory]
    [InlineData(1, 99.0, 100.0, OrderType.Limit)]    // kupno poniżej ceny = limit
    [InlineData(1, 101.0, 100.0, OrderType.Stop)]    // kupno powyżej = stop
    [InlineData(-1, 101.0, 100.0, OrderType.Limit)]  // sprzedaż powyżej = limit
    [InlineData(-1, 99.0, 100.0, OrderType.Stop)]    // sprzedaż poniżej = stop
    [InlineData(1, 100.0, 100.0, OrderType.Limit)]   // po cenie = limit
    [InlineData(-1, 100.0, 100.0, OrderType.Limit)]
    public void KindAt_FollowsPriceVsMark(int side, double price, double mark, OrderType expected) =>
        Assert.Equal(expected, TradeDesk.KindAt(side, price, mark));

    [Fact]
    public void HideTradeMarks_DefaultsOff_AndRoundTrips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.False(new SettingsStore(dir).Load().HideTradeMarks);
            new SettingsStore(dir).Save(new AppSettings { HideTradeMarks = true });
            Assert.True(new SettingsStore(dir).Load().HideTradeMarks);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
