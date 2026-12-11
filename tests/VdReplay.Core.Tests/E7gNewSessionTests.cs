using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.Core.Tests;

/// <summary>e7g-2, część D: start / koniec nowej sesji w czasie NY (DST), losowy start, presety, blind mode, poślizg SIM, zgodność starych plików.</summary>
public class E7gNewSessionTests
{
    private const long U = 1_000_000L;

    private static DateTime Ny(long us) => MarketTime.ToNewYork(us / U);

    [Fact]
    public void Rth_Open_Uses_The_Instrument_Open_In_New_York_Across_Dst()
    {
        // lato (EDT, UTC-4) i zima (EST, UTC-5): 09:30 NY = 13:30 / 14:30 UTC
        var summer = NewSessionPlan.StartUs(new DateOnly(2026, 8, 3), StartFrom.RthOpen, default, Instrument.Nq);
        var winter = NewSessionPlan.StartUs(new DateOnly(2026, 1, 13), StartFrom.RthOpen, default, Instrument.Nq);
        Assert.Equal(new DateTime(2026, 8, 3, 13, 30, 0), MarketTime.ToUtc(summer / U));
        Assert.Equal(new DateTime(2026, 1, 13, 14, 30, 0), MarketTime.ToUtc(winter / U));
        // MGC: RTH od 08:20 NY
        var mgc = NewSessionPlan.StartUs(new DateOnly(2026, 8, 3), StartFrom.RthOpen, default, Instrument.Mgc);
        Assert.Equal(new DateTime(2026, 8, 3, 8, 20, 0), Ny(mgc));
    }

    [Fact]
    public void Eth_Open_Is_18_Ny_Of_The_Day_Before_And_Monday_Starts_Sunday()
    {
        var mon = NewSessionPlan.StartUs(new DateOnly(2026, 8, 3), StartFrom.EthOpen, default, Instrument.Nq);
        Assert.Equal(new DateTime(2026, 8, 2, 18, 0, 0), Ny(mon));
        Assert.Equal(SessionDays.StartUs(new DateOnly(2026, 8, 3)), mon);
    }

    [Fact]
    public void Exact_Time_From_18_Belongs_To_The_Evening_Before()
    {
        var day = new DateOnly(2026, 3, 10);   // dzień po zmianie czasu w USA (8.03)
        Assert.Equal(new DateTime(2026, 3, 10, 3, 0, 0), Ny(NewSessionPlan.StartUs(day, StartFrom.Exact, new TimeOnly(3, 0), Instrument.Es)));
        Assert.Equal(new DateTime(2026, 3, 10, 17, 59, 0), Ny(NewSessionPlan.StartUs(day, StartFrom.Exact, new TimeOnly(17, 59), Instrument.Es)));
        Assert.Equal(new DateTime(2026, 3, 9, 20, 15, 0), Ny(NewSessionPlan.StartUs(day, StartFrom.Exact, new TimeOnly(20, 15), Instrument.Es)));
        // ten sam dzień handlowy co start ETH
        Assert.Equal(day, SessionDays.TradingDay(NewSessionPlan.StartUs(day, StartFrom.Exact, new TimeOnly(20, 15), Instrument.Es) / U));
    }

    [Fact]
    public void Custom_End_Is_17_Ny_Of_The_Last_Day()
    {
        var end = NewSessionPlan.EndUs(new DateOnly(2026, 11, 27));
        Assert.Equal(new DateTime(2026, 11, 27, 17, 0, 0), Ny(end));
        Assert.Equal(new DateTime(2026, 11, 27, 22, 0, 0), MarketTime.ToUtc(end / U));   // EST
    }

    [Fact]
    public void Random_Day_Skips_The_Last_Days_And_Is_Repeatable_With_A_Seed()
    {
        var days = new SortedSet<DateOnly>(Enumerable.Range(0, 40).Select(i => new DateOnly(2025, 1, 1).AddDays(i)));
        var last = days.TakeLast(NewSessionPlan.RandomKeepDays).ToHashSet();
        var rnd = new Random(42);
        for (var i = 0; i < 500; i++)
        {
            var d = NewSessionPlan.RandomDay(days, rnd)!.Value;
            Assert.Contains(d, days);
            Assert.DoesNotContain(d, last);
        }
        Assert.Equal(NewSessionPlan.RandomDay(days, new Random(5)), NewSessionPlan.RandomDay(days, new Random(5)));
        Assert.Null(NewSessionPlan.RandomDay([], rnd));
        // mało dni: wszystkie dozwolone
        var few = new SortedSet<DateOnly> { new(2025, 1, 2), new(2025, 1, 3) };
        Assert.Contains(NewSessionPlan.RandomDay(few, rnd)!.Value, few);
    }

    [Fact]
    public void Default_Name_Has_No_Date_In_Blind_Mode_And_Tags_Are_Parsed()
    {
        Assert.Equal("NQ 2026-08-03", NewSessionPlan.DefaultName("NQ", new DateOnly(2026, 8, 3), false, 1));
        Assert.Equal("NQ blind #4", NewSessionPlan.DefaultName("NQ", new DateOnly(2026, 8, 3), true, 4));
        Assert.Equal(["IB breakout", "London", "A+ setups"], NewSessionPlan.ParseTags(" IB breakout, London ,, A+ setups; london "));
    }

    [Fact]
    public void Presets_Save_Overwrite_Delete_And_Survive_A_Broken_File()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-presets-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var st = new SessionPresets(dir);
            Assert.Empty(st.List());
            st.Save(new SessionPreset { Name = "Prop 50K", Kind = SessionKind.PropFirm, Balance = 50_000, Symbol = "ES", StartFrom = StartFrom.Exact, ExactTime = "08:00", Blind = true, SlippageTicks = 1, Prop = new PropRules { MaxLoss = 2000, Drawdown = DrawdownKind.EodTrailing } });
            st.Save(new SessionPreset { Name = "NQ RTH", Tags = ["IB"] });
            st.Save(new SessionPreset { Name = "prop 50k", Balance = 100_000, Kind = SessionKind.PropFirm });   // ta sama nazwa = nadpisanie
            var l = st.List();
            Assert.Equal(2, l.Count);
            Assert.Equal(100_000, l.Single(p => p.Name == "prop 50k").Balance);
            Assert.Equal(["IB"], l.Single(p => p.Name == "NQ RTH").Tags);
            st.Save(new SessionPreset { Name = "Full", Kind = SessionKind.PropFirm, StartFrom = StartFrom.Exact, ExactTime = "08:00", Blind = true, RandomStart = true, Commission = 0.62, SlippageTicks = 2, Prop = new PropRules { MaxLoss = 2000, Drawdown = DrawdownKind.EodTrailing } });
            var f = new SessionPresets(dir).List().Single(p => p.Name == "Full");
            Assert.Equal((SessionKind.PropFirm, StartFrom.Exact, "08:00", true, true, 0.62, 2), (f.Kind, f.StartFrom, f.ExactTime, f.Blind, f.RandomStart, f.Commission, f.SlippageTicks));
            Assert.Equal((2000.0, DrawdownKind.EodTrailing), (f.Prop!.MaxLoss!.Value, f.Prop.Drawdown));
            Assert.Contains("\"PropFirm\"", File.ReadAllText(st.Path));   // enumy jako tekst
            Assert.True(st.Delete("NQ RTH"));
            Assert.False(st.Delete("NQ RTH"));
            Assert.Equal(2, st.List().Count);
            File.WriteAllText(st.Path, "{ not json");
            Assert.Empty(st.List());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Blind_Format_Keeps_Weekday_And_Time_Only()
    {
        var t = new DateTime(2026, 8, 4, 9, 30, 15);
        Assert.Equal("Tue 09:30", BlindDates.Blind(t, "dd.MM.yyyy HH:mm"));
        Assert.Equal("Tue 09:30:15", BlindDates.Blind(t, "ddd dd.MM.yyyy HH:mm:ss"));
        Assert.Equal("Tue", BlindDates.Blind(t, "dd.MM.yyyy"));
        // flaga globalna (BlindDates.Set) nie jest przełączana w testach — testy klas idą równolegle (separatory, oś)
        Assert.Equal("04.08 09:30", BlindDates.Format(t, "dd.MM HH:mm"));
        Assert.Equal("Aug", BlindDates.DateOnlyLabel("Aug"));
    }

    [Fact]
    public void Old_Session_File_Loads_Without_Blind_And_End_And_New_Fields_Round_Trip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-ns-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new SessionStore(dir);
            var s = store.Create("old", "NQ", 1_700_000_000L * U, ChartInterval.M5, SessionMode.Eth);
            var p = Path.Combine(store.Root, s.Id, "session.json");
            var json = File.ReadAllText(p).Replace("\"Blind\": false,", "").Replace("\"BlindRevealed\": false,", "").Replace("\"EndUs\": null,", "");
            Assert.DoesNotContain("Blind", json);
            File.WriteAllText(p, json);
            var old = store.Load(s.Id)!;
            Assert.False(old.Blind); Assert.Null(old.EndUs); Assert.False(old.DatesHidden);

            old.Blind = true; old.EndUs = 1_700_100_000L * U;
            store.Save(old);
            var back = store.Load(s.Id)!;
            Assert.True(back.DatesHidden); Assert.Equal(1_700_100_000L * U, back.EndUs);
            back.BlindRevealed = true; store.Save(back);
            Assert.False(store.Load(s.Id)!.DatesHidden);
            Assert.DoesNotContain("DatesHidden", File.ReadAllText(p));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // ---- poślizg ----
    private static SimBroker Broker(int slip)
    {
        var b = new SimBroker(s => new ContractSpec(s, s, 0.25, 0.5), 50_000) { SlippageTicks = slip };
        b.SetMark("MNQ", 100, 1000 * U);
        return b;
    }

    [Fact]
    public void Slippage_Hits_Market_Stop_And_Sl_But_Not_Limit_Or_Tp()
    {
        var b = Broker(2);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 1, sl: 95, tp: 110);
        Assert.Equal(100.5, b.Trades[0].Entry);           // kupno market: +2 ticki
        b.OnTick("MNQ", 1001 * U, 95);
        Assert.Equal(94.5, b.History[0].Exit);            // SL long: −2 ticki

        var c = Broker(2);
        c.PlaceOrder("MNQ", -1, OrderType.Limit, 1, price: 101, tp: 98);
        c.OnTick("MNQ", 1001 * U, 101);
        Assert.Equal(101, c.Trades[0].Entry);             // limit bez poślizgu
        c.OnTick("MNQ", 1002 * U, 98);
        Assert.Equal(98, c.History[0].Exit);              // TP bez poślizgu

        var d = Broker(1);
        d.PlaceOrder("MNQ", -1, OrderType.Stop, 1, price: 99);
        d.OnTick("MNQ", 1001 * U, 99);
        Assert.Equal(98.75, d.Trades[0].Entry);           // sprzedaż stop: −1 tick
        d.CloseTrade(d.Trades[0].Id);
        Assert.Equal(99.25, d.History[0].Exit);           // zamknięcie ręczne shorta: +1 tick

        var z = Broker(0);
        z.PlaceOrder("MNQ", 1, OrderType.Market, 1);
        Assert.Equal(100, z.Trades[0].Entry);              // domyślnie bez poślizgu
    }

    [Fact]
    public void Account_Slippage_Is_Saved_And_Old_Accounts_Read_As_Zero()
    {
        var acc = JsonSerializer.Deserialize<SimAccount>("{\"StartBalance\":25000,\"Commission\":1.2}")!;
        Assert.Equal(0, acc.SlippageTicks);
        var back = JsonSerializer.Deserialize<SimAccount>(JsonSerializer.Serialize(new SimAccount { SlippageTicks = 3 }))!;
        Assert.Equal(3, back.SlippageTicks);
    }

    [Theory]
    [InlineData("VD Dark", 0xFF111214u)]          // = tło obrazka baner-dashboard.png
    [InlineData("Light", 0xFFFFFFFFu)]            // = panel (bez zmian)
    [InlineData("High contrast", 0xFF0B0B0Bu)]    // = panel (bez zmian)
    public void Banner_Card_Color_Matches_The_Banner_In_Dark_And_The_Panel_Elsewhere(string theme, uint expected)
    {
        var c = VdReplay.Core.Theming.ThemeCatalog.ColorsOf(VdReplay.Core.Theming.ThemeCatalog.BuiltIns.First(t => t.Name == theme));
        Assert.Equal(expected, c["BannerColor"]);
    }

    [Fact]
    public void Prop_Session_Starts_The_Challenge_With_The_Balance()
    {
        var acc = new SimAccount { StartBalance = 100_000 };
        var b = new SimBroker(acc.Spec, acc.StartBalance);
        b.StartProp(new PropRules { AccountSize = 100_000, MaxLoss = 3000 });
        Assert.True(b.PropOn);
        Assert.Equal(100_000, b.StartBalance);
        Assert.Equal(97_000, b.PropFloor);
    }
}
