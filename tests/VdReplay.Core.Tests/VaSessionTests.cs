using System.Text.Json;
using VdReplay.Core.Data;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class VaSessionTests
{
    private static long U(int y, int mo, int d, int h = 0, int mi = 0) => (long)(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds;

    private static (long From, long To) One(StepSession s, Instrument i, int f, int t, long at) =>
        Assert.Single(VaSessions.Windows(s, i, f, t, at, at + 1), w => w.From <= at && at < w.To);

    [Fact]
    public void CurrentSession_Starts_At_Rth_Open_Or_Rth_Close_And_Skips_The_Weekend()
    {
        var nq = Instrument.Nq;
        // wtorek 14.07.2026 (EDT): w RTH -> otwarcie RTH 13:30 UTC; po RTH -> zamknięcie 20:00 UTC; przed RTH -> wczorajsze zamknięcie
        Assert.Equal(U(2026, 7, 14, 13, 30), VaSessions.CurrentSessionStart(nq, U(2026, 7, 14, 15)));
        Assert.Equal(U(2026, 7, 14, 20), VaSessions.CurrentSessionStart(nq, U(2026, 7, 14, 22)));
        Assert.Equal(U(2026, 7, 13, 20), VaSessions.CurrentSessionStart(nq, U(2026, 7, 14, 3)));
        // poniedziałek rano i niedzielny wieczór -> piątkowe zamknięcie; zima: 21:00 UTC
        Assert.Equal(U(2026, 7, 10, 20), VaSessions.CurrentSessionStart(nq, U(2026, 7, 13, 6)));
        Assert.Equal(U(2026, 7, 10, 20), VaSessions.CurrentSessionStart(nq, U(2026, 7, 12, 23)));
        Assert.Equal(U(2026, 1, 13, 14, 30), VaSessions.CurrentSessionStart(nq, U(2026, 1, 13, 15)));
        // Range: okres CurrentSession bierze podany początek, bez niego spada na dzień handlowy
        var r = U(2026, 7, 14, 15, 1);
        Assert.Equal((U(2026, 7, 14, 13, 30), r), VaPeriods.Range(VaPeriod.CurrentSession, r, 0, 0, 0, U(2026, 7, 14, 13, 30)));
        Assert.Equal((VaPeriods.Start(r - 1, VaUnit.Days, 1), r), VaPeriods.Range(VaPeriod.CurrentSession, r, 0, 0, 0));
    }

    [Fact]
    public void Old_Saved_Periods_Still_Load_And_Current_Session_Round_Trips()
    {
        var s = JsonSerializer.Deserialize<SideProfileSettings>("{\"Periods\":[0,3,10]}")!;
        s.Normalize();
        Assert.Equal([VaPeriod.Min15, VaPeriod.Today, VaPeriod.VisibleRange], s.Periods);
        s.Toggle(VaPeriod.CurrentSession);
        var back = JsonSerializer.Deserialize<SideProfileSettings>(JsonSerializer.Serialize(s))!;
        back.Normalize();
        Assert.True(back.Has(VaPeriod.CurrentSession));
        Assert.Equal(4, back.Periods.Count);
    }

    [Fact]
    public void Rth_Nq_Follows_Ny_Dst_And_The_Gap_Weeks()
    {
        // lato: 09:30-16:00 EDT = 13:30-20:00 UTC; zima: 14:30-21:00 UTC
        Assert.Equal((U(2026, 7, 14, 13, 30), U(2026, 7, 14, 20)), One(StepSession.Rth, Instrument.Nq, 0, 0, U(2026, 7, 14, 15)));
        Assert.Equal((U(2026, 1, 13, 14, 30), U(2026, 1, 13, 21)), One(StepSession.Rth, Instrument.Nq, 0, 0, U(2026, 1, 13, 15)));
        // USA zmieniają czas 8.03.2026, Europa 29.03 — w tym tygodniu NY–PL = 5 h; sesja RTH wypada o 15:30-22:00 PL, nie 15:30-22:00 +/-1
        var w = One(StepSession.Rth, Instrument.Nq, 0, 0, U(2026, 3, 16, 15));          // 16.03 poniedziałek: NY już EDT, PL jeszcze CET
        Assert.Equal((U(2026, 3, 16, 13, 30), U(2026, 3, 16, 20)), w);
        Assert.Equal("14:30", MarketTime.ToWarsaw(w.From).ToString("HH:mm"));            // 5 h różnicy: 09:30 NY = 14:30 PL
        // jesień: Europa wraca 25.10, USA 1.11 — tydzień 26.10-30.10 znów 5 h
        var a = One(StepSession.Rth, Instrument.Nq, 0, 0, U(2026, 10, 27, 15));
        Assert.Equal((U(2026, 10, 27, 13, 30), U(2026, 10, 27, 20)), a);
        Assert.Equal("14:30", MarketTime.ToWarsaw(a.From).ToString("HH:mm"));
        // dzień zmiany czasu w USA (niedziela 8.03 nie ma RTH; poniedziałek ma 13:30 UTC), listopad: 2.11 poniedziałek = 14:30 UTC
        Assert.Equal(U(2026, 11, 2, 14, 30), One(StepSession.Rth, Instrument.Nq, 0, 0, U(2026, 11, 2, 16)).From);
    }

    [Fact]
    public void Rth_Mgc_Uses_Its_Own_Hours_Same_As_The_Chart_Switch()
    {
        Assert.Equal((U(2026, 7, 14, 12, 20), U(2026, 7, 14, 17, 30)), One(StepSession.Rth, Instrument.Mgc, 0, 0, U(2026, 7, 14, 14)));
        Assert.Equal((U(2026, 1, 13, 13, 20), U(2026, 1, 13, 18, 30)), One(StepSession.Rth, Instrument.Mgc, 0, 0, U(2026, 1, 13, 14)));
        // te same godziny, których używa CandleLocator przy trybie RTH: minuta w oknie = świeca, poza nim = brak
        var loc = new CandleLocator(ChartInterval.M5, SessionMode.Rth, Instrument.Mgc);
        var w = One(StepSession.Rth, Instrument.Mgc, 0, 0, U(2026, 7, 14, 14));
        Assert.True(loc.TryStart(w.From, out _)); Assert.True(loc.TryStart(w.To - 60, out _));
        Assert.False(loc.TryStart(w.From - 60, out _)); Assert.False(loc.TryStart(w.To, out _));
    }

    [Fact]
    public void Eth_Is_The_Trading_Day_Like_The_1D_Candle_Over_The_Dst_Change()
    {
        // wtorek 14.07: poprzedni dzień 18:00 EDT (22:00 UTC) -> 17:00 EDT (21:00 UTC)
        Assert.Equal((U(2026, 7, 13, 22), U(2026, 7, 14, 21)), One(StepSession.Eth, Instrument.Nq, 0, 0, U(2026, 7, 14, 5)));
        Assert.Equal((U(2026, 1, 12, 23), U(2026, 1, 13, 22)), One(StepSession.Eth, Instrument.Nq, 0, 0, U(2026, 1, 13, 5)));
        // poniedziałek 9.03 (dzień po zmianie USA): niedziela 18:00 EDT = 22:00 UTC (tydzień wcześniej było 23:00)
        Assert.Equal((U(2026, 3, 8, 22), U(2026, 3, 9, 21)), One(StepSession.Eth, Instrument.Nq, 0, 0, U(2026, 3, 9, 8)));
        // poniedziałek 2.11 po zmianie jesiennej: niedziela 18:00 EST = 23:00 UTC
        Assert.Equal((U(2026, 11, 1, 23), U(2026, 11, 2, 22)), One(StepSession.Eth, Instrument.Nq, 0, 0, U(2026, 11, 2, 8)));
        // początek zgodny z początkiem świecy 1D wykresu
        var m1 = Enumerable.Range(0, 3 * 1440).Select(i => new M1Bar { Time = U(2026, 7, 12, 22) + i * 60L, Open = 1, High = 1, Low = 1, Close = 1, Volume = 1 }).ToArray();
        var days = Aggregator.Aggregate(m1, ChartInterval.D1, SessionMode.Eth, Instrument.Nq);
        Assert.Contains(days, c => c.Time == U(2026, 7, 13, 22));
        // brak sesji sob/nie
        Assert.DoesNotContain(VaSessions.Windows(StepSession.Eth, Instrument.Nq, 0, 0, U(2026, 7, 17, 22), U(2026, 7, 20, 20)), w => w.From >= U(2026, 7, 17, 22) && w.From < U(2026, 7, 19, 22));
    }

    [Fact]
    public void Custom_Is_Polish_Time_Also_Over_Midnight_And_Over_Both_Dst_Changes()
    {
        // 15:30-17:00 PL: lato CEST = 13:30-15:00 UTC, zima CET = 14:30-16:00 UTC
        Assert.Equal((U(2026, 7, 14, 13, 30), U(2026, 7, 14, 15)), One(StepSession.Custom, Instrument.Nq, 15 * 60 + 30, 17 * 60, U(2026, 7, 14, 14)));
        Assert.Equal((U(2026, 1, 13, 14, 30), U(2026, 1, 13, 16)), One(StepSession.Custom, Instrument.Nq, 15 * 60 + 30, 17 * 60, U(2026, 1, 13, 15)));
        // Europa zmienia czas 29.03 (niedziela) — w poniedziałek 30.03 jest już CEST, w piątek 27.03 jeszcze CET
        Assert.Equal(U(2026, 3, 27, 14, 30), One(StepSession.Custom, Instrument.Nq, 930, 1020, U(2026, 3, 27, 15)).From);
        Assert.Equal(U(2026, 3, 30, 13, 30), One(StepSession.Custom, Instrument.Nq, 930, 1020, U(2026, 3, 30, 14)).From);
        Assert.Equal(U(2026, 10, 23, 13, 30), One(StepSession.Custom, Instrument.Nq, 930, 1020, U(2026, 10, 23, 14)).From);   // przed 25.10: CEST
        Assert.Equal(U(2026, 10, 26, 14, 30), One(StepSession.Custom, Instrument.Nq, 930, 1020, U(2026, 10, 26, 15)).From);   // po: CET
        // przez północ: 22:00-02:00 PL (lato) = 20:00-00:00 UTC następnego dnia
        var w = One(StepSession.Custom, Instrument.Nq, 22 * 60, 2 * 60, U(2026, 7, 14, 22, 30));
        Assert.Equal((U(2026, 7, 14, 20), U(2026, 7, 15, 0)), w);
        var w2 = One(StepSession.Custom, Instrument.Nq, 22 * 60, 2 * 60, U(2026, 7, 14, 23, 30));   // 01:30 PL następnego dnia — to samo okno z poprzedniej daty
        Assert.Equal(w, w2);
        // jedno okno na sesję, bez dubli
        var all = VaSessions.Windows(StepSession.Custom, Instrument.Nq, 22 * 60, 2 * 60, U(2026, 7, 14), U(2026, 7, 17));
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.All(all, x => Assert.Equal(4 * 3600, x.To - x.From));
    }

    [Fact]
    public void Hhmm_Parsing_And_Labels()
    {
        Assert.True(VaSessions.TryParseHhmm("15:30", out var m)); Assert.Equal(930, m);
        Assert.True(VaSessions.TryParseHhmm("1730", out m)); Assert.Equal(1050, m);
        Assert.True(VaSessions.TryParseHhmm(" 9:05 ", out m)); Assert.Equal(545, m);
        Assert.False(VaSessions.TryParseHhmm("24:00", out _)); Assert.False(VaSessions.TryParseHhmm("abc", out _)); Assert.False(VaSessions.TryParseHhmm("12:60", out _));
        Assert.Equal("15:30–17:00 Warsaw", VaSessions.Label(StepSession.Custom, 930, 1020));
        Assert.Equal("RTH", VaSessions.Label(StepSession.Rth, 0, 0));
    }

    [Fact]
    public void Old_Settings_Without_Mode_Migrate_To_Period_And_New_Ones_Round_Trip()
    {
        var old = JsonSerializer.Deserialize<VaSettings>("""{"Steps":[{"Enabled":true,"Unit":1,"Value":4,"Field":3}]}""")!;
        old.Normalize();
        Assert.Equal(StepMode.Period, old.Steps[0].Mode); Assert.True(old.Steps[0].Enabled); Assert.Equal(4, old.Steps[0].Value); Assert.Equal(VaUnit.Hours, old.Steps[0].Unit);
        Assert.Equal(StepMode.Period, old.Steps[3].Mode);

        var v = new VaSettings();
        v.Steps[1].Mode = StepMode.Session; v.Steps[1].Session = StepSession.Custom; v.Steps[1].CustomFromMin = 22 * 60; v.Steps[1].CustomToMin = 120;
        var spec = ChartSpec.Of("NQ", "5m", "ETH"); spec.Va = v;
        var back = JsonSerializer.Deserialize<ChartSpec>(JsonSerializer.Serialize(spec.Clone()))!.Va!;
        back.Normalize();
        Assert.Equal((StepMode.Session, StepSession.Custom, 1320, 120), (back.Steps[1].Mode, back.Steps[1].Session, back.Steps[1].CustomFromMin, back.Steps[1].CustomToMin));
        Assert.Equal("22:00–02:00 Warsaw", back.Steps[1].SessionLabel);

        var broken = JsonSerializer.Deserialize<VaSettings>("""{"Steps":[{"Mode":9,"Session":7,"CustomFromMin":5000,"CustomToMin":-3}]}""")!;
        broken.Normalize();
        Assert.Equal((StepMode.Period, StepSession.Rth, 1439, 0), (broken.Steps[0].Mode, broken.Steps[0].Session, broken.Steps[0].CustomFromMin, broken.Steps[0].CustomToMin));
    }
}
