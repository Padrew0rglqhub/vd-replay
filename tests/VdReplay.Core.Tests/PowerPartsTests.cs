using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

/// <summary>Big trades: podział dnia na część ETH i RTH (osobne ustawienia na tym samym wykresie) oraz wybór presetów dla każdej części.</summary>
public class PowerPartsTests
{
    private const double Tick = 0.25;
    private static readonly (long From, long To)[] Rth = [(1000, 2000)];     // okno RTH w sekundach; reszta to ETH

    private static PowerTradeSettings S(int total) => new() { Enabled = true, TotalVolume = total, IntervalSec = 5, BasisSec = 300 };

    /// <summary>Ticki (sekunda, wolumen) po stałej cenie, kupno; wolumen dzieli się na transakcje po 100.</summary>
    private static TickDay Ticks(params (double Sec, long Vol)[] bursts)
    {
        var t = new List<long>(); var v = new List<long>();
        foreach (var (sec, vol) in bursts)
        {
            var n = 0;
            for (var left = vol; left > 0; left -= 100, n++) { t.Add((long)(sec * 1e6) + n * 1000); v.Add(Math.Min(100, left)); }
        }
        var o = t.Select((x, i) => (x, i)).OrderBy(z => z.x).Select(z => z.i).ToArray();
        return new TickDay(o.Select(i => t[i]).ToArray(), o.Select(_ => 100.0).ToArray(), o.Select(i => v[i]).ToArray(), o.Select(_ => TickDay.AggrBuy).ToArray(), o.Length);
    }

    // ETH 400 (pasuje do 300), RTH 400 (nie pasuje do 500), RTH 600 (pasuje), po każdej serii drobna transakcja zamykająca okno
    private static TickDay Day() => Ticks((100, 400), (110, 1), (1100, 400), (1200, 600), (1300, 1), (2500, 1));

    [Fact]
    public void Eth_Uses_300_And_Rth_Uses_500_On_The_Same_Day()
    {
        var zs = PowerTrades.Detect(Day(), 0, 3000_000_000, S(300), S(500), Rth, Tick);
        Assert.Equal(2, zs.Count);
        Assert.Equal(400, zs[0].Volume); Assert.False(zs[0].Rth);
        Assert.Equal(600, zs[1].Volume); Assert.True(zs[1].Rth);
        // bez podziału ten sam próg 300 złapałby też 400 z RTH
        Assert.Equal(3, PowerTrades.Detect(Day(), 0, 3000_000_000, S(300), Tick).Count);
    }

    [Fact]
    public void Window_State_Restarts_At_The_Session_Boundary()
    {
        // 250 tuż przed granicą (ETH) i 250 tuż po niej (RTH) w jednym 5-sekundowym oknie: razem 500, ale strefa nie przechodzi przez granicę
        var td = Ticks((998, 250), (1001, 250), (1100, 1));
        Assert.Empty(PowerTrades.Detect(td, 0, 3000_000_000, S(300), S(300), Rth, Tick));
        var one = PowerTrades.Detect(td, 0, 3000_000_000, S(300), Tick);
        Assert.Single(one); Assert.Equal(500, one[0].Volume);
    }

    [Fact]
    public void Zone_Belongs_To_The_Part_Of_Its_First_Trade()
    {
        // 600 zaczyna się w RTH tuż przed 2000 i jest oceniana na granicy ustawieniami RTH (500); 400 po granicy to osobna strefa ETH (300)
        var td = Ticks((1998, 600), (2001, 400), (2100, 1));
        var zs = PowerTrades.Detect(td, 0, 3000_000_000, S(300), S(500), Rth, Tick);
        Assert.Equal(2, zs.Count);
        Assert.True(zs[0].Rth); Assert.Equal(600, zs[0].Volume);
        Assert.False(zs[1].Rth); Assert.Equal(400, zs[1].Volume);
    }

    [Fact]
    public void Rth_Only_Chart_Has_No_Eth_Part()
    {
        var sc = new PowerTrades.Scan(Day(), 0, null, Rth) { EthOff = true };
        PowerTrades.Advance(sc, 3000_000_000, S(300), Tick, null, S(500));
        Assert.Single(sc.Zones); Assert.True(sc.Zones[0].Rth); Assert.Equal(600, sc.Zones[0].Volume);
    }

    [Fact]
    public void Disabled_Rth_Part_Makes_No_Zones()
    {
        var sc = new PowerTrades.Scan(Day(), 0, null, Rth) { RthOff = true };
        PowerTrades.Advance(sc, 3000_000_000, S(300), Tick, null, S(500));
        Assert.Single(sc.Zones); Assert.False(sc.Zones[0].Rth);
    }

    [Fact]
    public void Resumed_Scan_Equals_One_Shot_And_Signature_Tracks_Both_Parts()
    {
        var one = PowerTrades.Detect(Day(), 0, 3000_000_000, S(300), S(500), Rth, Tick);
        var sc = new PowerTrades.Scan(Day(), 0, null, Rth);
        foreach (var to in new long[] { 105_000_000, 1150_000_000, 1250_000_000, 1999_000_000, 3000_000_000 }) PowerTrades.Advance(sc, to, S(300), Tick, null, S(500));
        Assert.Equal(one, sc.Zones);
        Assert.NotEqual(PowerTrades.SigOf(S(300), S(500)), PowerTrades.SigOf(S(300), S(501)));
        Assert.NotEqual(PowerTrades.SigOf(S(300), S(500)), PowerTrades.SigOf(S(300), S(500), ethOff: true));
    }

    [Fact]
    public void Session_Filter_Of_An_Instance_Still_Applies_Inside_A_Part()
    {
        var sr = S(500); sr.Session = PtSession.Custom; sr.CustomFromMin = 0; sr.CustomToMin = 1;    // okno poza danymi: RTH nic nie widzi
        var sc = new PowerTrades.Scan(Day(), 0, null, Rth, [(0L, 1L)]);
        PowerTrades.Advance(sc, 3000_000_000, S(300), Tick, null, sr);
        Assert.Single(sc.Zones); Assert.False(sc.Zones[0].Rth);
    }

    [Fact]
    public void Pick_Per_Part_Order_And_Chart_Mode_Is_Irrelevant()
    {
        static PowerPreset P(string n, string? i, PresetSession s) => new() { Name = n, Instrument = i, Session = s };
        var instEth = P("instEth", "MNQ", PresetSession.Eth); var instAny = P("instAny", "MNQ", PresetSession.Any); var anyRth = P("anyRth", null, PresetSession.Rth);
        var b = new PowerPresetBook { Presets = [new PowerPreset { Name = "Default", IsDefault = true }, anyRth, instAny, instEth] };
        b.Normalize();
        Assert.Same(instEth, b.Pick("MNQ", false));      // instrument + ta część
        Assert.Same(instAny, b.Pick("MNQ", true));       // instrument + Any wygrywa z samą częścią RTH
        Assert.Same(anyRth, b.Pick("MGC", true));        // dowolny instrument + ta część
        Assert.Same(b.Default, b.Pick("MGC", false));
    }

    [Fact]
    public void Preset_Applies_To_And_Is_Captured_From_The_Rth_Set()
    {
        var p = new PowerPreset { Name = "x" }; p.Power[1].Enabled = true; p.Power[1].TotalVolume = 500;
        var va = new VaSettings();
        Assert.Null(va.PowerRth);
        p.ApplyTo(va, rthPart: true, withTable: false);
        Assert.NotNull(va.PowerRth); Assert.Equal(500, va.PowerRth![1].TotalVolume); Assert.Equal(100, va.Power[1].TotalVolume);   // część ETH nietknięta
        Assert.True(va.PowerOn);
        p.ApplyTo(va, rthPart: false, withTable: false);
        va.PowerRth[2].MinTrade = 7;
        Assert.False(p.CaptureFrom(va, false));          // ETH bez zmian
        Assert.True(p.CaptureFrom(va, true)); Assert.Equal(7, p.Power[2].MinTrade);
        // zapis układu nie niesie zestawu RTH (wczytują go presety), a stare zapisy działają bez zmian
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<VaSettings>(System.Text.Json.JsonSerializer.Serialize(va))!.PowerRth);
    }

    [Fact]
    public void InRth_Follows_Instrument_Hours_In_Ny_Time()
    {
        var mnq = Instrument.ByUiName("MNQ");
        long Sec(int d, int h, int m, int s) => new DateTimeOffset(2026, 1, d, h, m, s, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.False(VaSessions.InRth(mnq, Sec(13, 14, 29, 59)));   // wtorek, zima: RTH 14:30-21:00 UTC
        Assert.True(VaSessions.InRth(mnq, Sec(13, 14, 30, 0)));
        Assert.True(VaSessions.InRth(mnq, Sec(13, 20, 59, 59)));
        Assert.False(VaSessions.InRth(mnq, Sec(13, 21, 0, 0)));
        Assert.False(VaSessions.InRth(mnq, Sec(17, 16, 0, 0)));     // sobota
    }
}
