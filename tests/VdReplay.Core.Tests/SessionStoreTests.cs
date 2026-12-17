using VdReplay.Core.Charting;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class SessionStoreTests
{
    [Fact]
    public void Create_Save_Load_Roundtrip_Keeps_Cursor_And_Settings()
    {
        using var tmp = new TempDir();
        var store = new SessionStore(tmp.Path);
        var s = store.Create("NQ 2026-08-12", "MNQ", 1_786_000_000_000_000L, ChartInterval.Parse("90m"), SessionMode.Rth);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "sessions", s.Id, "session.json")));
        s.CursorUs = 1_786_000_123_456_789L; s.Workspace!.Charts[0].Interval = "2h";
        store.Save(s);
        var l = store.Load(s.Id)!;
        Assert.Equal(1_786_000_123_456_789L, l.CursorUs);   // dokładnie do mikrosekundy
        Assert.Equal(1_786_000_000_000_000L, l.StartUs);
        Assert.Equal("2h", l.Interval); Assert.Equal(SessionMode.Rth, l.SessionMode);
        Assert.Equal("MNQ", l.Symbol); Assert.Equal("NQ 2026-08-12", l.Name);
        Assert.True(l.ModifiedUtc >= l.CreatedUtc);
    }

    [Fact]
    public void Saved_Cursor_Never_Goes_Backwards()
    {
        using var tmp = new TempDir();
        var store = new SessionStore(tmp.Path);
        var s = store.Create("x", "ES", 1000, ChartInterval.M5, SessionMode.Eth);
        s.CursorUs = 5000; store.Save(s);
        var stale = store.Load(s.Id)!; stale.CursorUs = 2000; store.Save(stale);
        Assert.Equal(5000, store.Load(s.Id)!.CursorUs);
    }

    [Fact]
    public void List_Is_Newest_First_Skips_Broken_Files_And_Delete_Removes()
    {
        using var tmp = new TempDir();
        var store = new SessionStore(tmp.Path);
        var a = store.Create("a", "MNQ", 1, ChartInterval.M5, SessionMode.Eth);
        Thread.Sleep(1100);
        var b = store.Create("b", "ES", 2, ChartInterval.M5, SessionMode.Eth);
        Thread.Sleep(1100);
        var c = store.Create("c", "MGC", 3, ChartInterval.M5, SessionMode.Eth);
        Directory.CreateDirectory(Path.Combine(tmp.Path, "sessions", "broken"));
        File.WriteAllText(Path.Combine(tmp.Path, "sessions", "broken", "session.json"), "{ nie json");
        Directory.CreateDirectory(Path.Combine(tmp.Path, "sessions", "empty"));
        Assert.Equal(["c", "b", "a"], store.List().Select(s => s.Name));
        store.Delete(b.Id);
        Assert.Equal(["c", "a"], store.List().Select(s => s.Name));
        Assert.Null(store.Load(b.Id));
        Assert.False(Directory.Exists(Path.Combine(tmp.Path, "sessions", b.Id)));
    }

    [Fact]
    public void Rename_Via_Save_And_Empty_Name_Falls_Back_To_Symbol()
    {
        using var tmp = new TempDir();
        var store = new SessionStore(tmp.Path);
        var s = store.Create("  ", "MGC", 1, ChartInterval.M5, SessionMode.Eth);
        Assert.Equal("MGC", s.Name);
        s.Name = "Złoto – otwarcie"; store.Save(s);
        Assert.Equal("Złoto – otwarcie", store.Load(s.Id)!.Name);
    }

    [Fact]
    public void Missing_Folder_Lists_Nothing() => Assert.Empty(new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-nope-" + Guid.NewGuid().ToString("N"))).List());
}

public class PlTimeTests
{
    [Theory]
    [InlineData("2026-08-12", "15:30", 2026, 8, 12, 13, 30)]    // lato: PL = UTC+2
    [InlineData("12.08.2026", "15:30", 2026, 8, 12, 13, 30)]
    [InlineData("2026-01-15", "09:05", 2026, 1, 15, 8, 5)]      // zima: UTC+1
    [InlineData("2026-03-29", "03:30", 2026, 3, 29, 1, 30)]     // dzień zmiany czasu w PL (po przeskoku)
    [InlineData("2026-10-25", "02:30", 2026, 10, 25, 1, 30)]    // dwuznaczna godzina → późniejsza (zimowa)
    public void Parses_Polish_Local_Time_To_Utc(string d, string t, int y, int mo, int dd, int h, int mi)
    {
        Assert.True(PlTime.TryParse(d, t, out var us, out var err), err);
        Assert.Equal((new DateTime(y, mo, dd, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / 10, us);
    }

    [Theory]
    [InlineData("2026-03-29", "02:30")] [InlineData("2026-13-01", "10:00")] [InlineData("abc", "10:00")] [InlineData("2026-08-12", "25:00")] [InlineData("2026-08-12", "")]
    public void Rejects_Bad_Input(string d, string t)
    {
        Assert.False(PlTime.TryParse(d, t, out _, out var err));
        Assert.NotEmpty(err);
    }

    [Fact]
    public void Format_And_Split_Roundtrip()
    {
        Assert.True(PlTime.TryParse("2026-08-12", "15:03", out var us, out _));
        Assert.Equal("Wed 12.08.2026 15:03:27", PlTime.Format(us + 27_000_000L));
        Assert.Equal(("2026-08-12", "15:03"), PlTime.Split(us));
    }
}

public class SessionLayoutTests
{
    [Fact]
    public void Old_Single_Symbol_File_Loads_As_Layout_1_With_One_Chart()
    {
        using var tmp = new TempDir();
        var dir = Path.Combine(tmp.Path, "sessions", "old1");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "session.json"), """
            { "Id": "old1", "Name": "ES stara", "Symbol": "ES", "StartUs": 100, "CursorUs": 250, "Interval": "15m", "Mode": "RTH",
              "CreatedUtc": "2026-11-01T10:00:00Z", "ModifiedUtc": "2026-11-01T11:00:00Z" }
            """);
        var s = new SessionStore(tmp.Path).Load("old1")!;
        Assert.NotNull(s);
        Assert.Equal(250, s.CursorUs);
        var w = s.Workspace!;
        Assert.Equal("1", w.Layout);
        var c = Assert.Single(w.Charts);
        Assert.Equal(("ES", "15m", "RTH"), (c.Symbol, c.Interval, c.Mode));
        Assert.False(c.Detached); Assert.Equal(0, c.Slot);
        Assert.Equal("ES", s.SymbolsLabel);
        Assert.Single(new SessionStore(tmp.Path).List());
    }

    [Fact]
    public void Layout_Charts_Detached_Windows_And_Active_Roundtrip()
    {
        using var tmp = new TempDir();
        var store = new SessionStore(tmp.Path);
        var ws = new ChartLayoutState
        {
            Layout = "3", Active = 2, SplitA = 0.62, SplitB = 0.35,
            Charts =
            [
                ChartSpec.Of("MNQ", "1m", "ETH", 0),
                ChartSpec.Of("ES", "5m", "RTH", 2),
                new ChartSpec { Symbol = "MGC", Interval = "90m", Mode = "ETH", Detached = true, Slot = -1, Left = -1700, Top = 40, Width = 1200, Height = 700, Maximized = true },
                ChartSpec.Of("MNQ", "15m", "ETH", 1),
            ],
        };
        var s = store.Create("układ", 1000, ws);
        s.CursorUs = 5555; store.Save(s);
        var l = store.Load(s.Id)!;
        var w = l.Workspace!;
        Assert.Equal("3", w.Layout); Assert.Equal(2, w.Active);
        Assert.Equal(0.62, w.SplitA); Assert.Equal(0.35, w.SplitB);
        Assert.Equal(["MNQ", "ES", "MGC", "MNQ"], w.Charts.Select(c => c.Symbol));
        Assert.Equal(["1m", "5m", "90m", "15m"], w.Charts.Select(c => c.Interval));
        Assert.Equal([0, 2, -1, 1], w.Charts.Select(c => c.Slot));
        var d = w.Charts[2];
        Assert.True(d.Detached); Assert.True(d.Maximized);
        Assert.Equal((-1700, 40, 1200, 700), (d.Left, d.Top, d.Width, d.Height));
        Assert.Equal("MNQ+ES+MGC", l.SymbolsLabel);
        Assert.Equal(("MGC", "90m"), (l.Symbol, l.Interval));   // pola zgodności wstecz = aktywny wykres (indeks 2)
    }

    [Fact]
    public void Normalize_Repairs_Broken_State()
    {
        var w = new ChartLayoutState
        {
            Layout = "7", Active = 99,
            Charts = [ChartSpec.Of("XX", "3x", "??", 5), ChartSpec.Of("ES", "5m", "ETH", 5), ChartSpec.Of("MGC", "1h", "RTH", 5)],
        };
        w.Normalize();
        Assert.Equal("3", w.Layout);                                // 3 wykresy w głównym oknie → układ urósł
        Assert.Equal(3, w.Charts.Select(c => c.Slot).Distinct().Count());
        Assert.All(w.Charts, c => Assert.InRange(c.Slot, 0, 2));
        Assert.Equal(["MNQ", "ES", "MGC"], w.Charts.Select(c => c.Symbol));
        Assert.Equal("5m", w.Charts[0].Interval); Assert.Equal("ETH", w.Charts[0].Mode);
        Assert.InRange(w.Active, 0, 2);

        var allDetached = new ChartLayoutState { Charts = [new ChartSpec { Detached = true }, new ChartSpec { Detached = true }] };
        allDetached.Normalize();
        Assert.Contains(allDetached.Charts, c => !c.Detached);
    }

    [Theory]
    [InlineData("1", 1, "2h")] [InlineData("2h", 2, "3")] [InlineData("2v", 2, "3")] [InlineData("3", 3, "4")] [InlineData("4", 4, null)]
    public void Layout_Slots_And_Growth(string layout, int slots, string? larger)
    {
        Assert.Equal(slots, ChartLayouts.Slots(layout));
        Assert.Equal(larger, ChartLayouts.Larger(layout));
    }
}
