using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>Testy zmieniające globalną listę instrumentów — osobna kolekcja bez równoległości (reszta testów widzi tylko wbudowane).</summary>
[CollectionDefinition("instruments", DisableParallelization = true)]
public sealed class InstrumentsCollection { }

/// <summary>Katalog tymczasowy &lt;data&gt; + sprzątanie listy instrumentów usera.</summary>
public sealed class TempData : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "vdr-e7f-test-" + Guid.NewGuid().ToString("N")[..8]);
    public TempData() => Directory.CreateDirectory(Dir);
    public void Write(string rel, string text) { var p = Path.Combine(Dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
    public void Dispose()
    {
        Instrument.SetUser([]);
        Instrument.SetBuiltinWithData(Instrument.Builtin);
        try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

[Collection("instruments")]
public class UserInstrumentTests
{
    private const string Gold = """
        { "name": "XAUUSD", "description": "Gold spot", "tickSize": 0.01, "pointValue": 100, "currency": "USD",
          "rthOpen": "08:20", "rthClose": "13:30", "sessionTimeZone": "America/New_York", "commission": 1.5, "dataKind": "quotes" }
        """;

    [Fact]
    public void Json_File_Becomes_Instrument_With_Quotes_And_Own_Folder()
    {
        using var t = new TempData();
        t.Write("instruments/XAUUSD.json", Gold);
        var errors = InstrumentCatalog.LoadAndRegister(t.Dir);
        Assert.Empty(errors);
        var g = Instrument.Find("xauusd");
        Assert.NotNull(g);
        Assert.True(g!.IsUser);
        Assert.Equal(TickDataKind.Quotes, g.DataKind);
        Assert.False(g.HasTradeData);
        Assert.Equal(new TimeSpan(8, 20, 0), g.RthOpen);
        Assert.Equal(1.0, g.TickValue, 9);
        Assert.Equal(Path.GetFullPath(Path.Combine(t.Dir, "tiki", "XAUUSD")), g.TickDir("Z:/ignored"));
        Assert.Equal(["MNQ", "ES", "MGC", "XAUUSD"], Instrument.All.Select(i => i.UiName));
        // wbudowane bez zmian
        Assert.Same(Instrument.Nq, Instrument.ByUiName("MNQ"));
        Assert.Equal(Path.Combine("A:/x", "tiki", "MNQ"), Instrument.Nq.TickDir("A:/x"));
    }

    [Fact]
    public void Sim_Contract_Uses_Point_Value_And_Default_Commission()
    {
        using var t = new TempData();
        t.Write("instruments/XAUUSD.json", Gold);
        InstrumentCatalog.LoadAndRegister(t.Dir);
        var c = Contracts.Get("XAUUSD");
        Assert.Equal("XAUUSD", c.Underlying);
        Assert.Equal(100, c.PointValue, 9);
        Assert.Equal(1.5, c.Commission);
        Assert.Equal("XAUUSD", Contracts.DefaultFor("XAUUSD"));
        Assert.Equal(1.5, new SimAccount().Spec("XAUUSD").Commission);          // konto bez prowizji: domyślna instrumentu
        Assert.Equal(3, new SimAccount { Commission = 3 }.Spec("XAUUSD").Commission);
        Assert.Equal(0, new SimAccount().Spec("MNQ").Commission);               // wbudowane jak dziś
        // P/L z wartości punktu: 2,50 $ ruchu × 100 = 250 na lot
        var b = new SimBroker(s => new SimAccount().Spec(s) with { Commission = 0 });
        Assert.Equal(250, Sizing.MoneyPerContract(b.Spec("XAUUSD"), 2000, 2002.5), 6);
    }

    [Fact]
    public void Other_Zone_Is_Converted_To_New_York_And_All_Day()
    {
        using var t = new TempData();
        t.Write("instruments/DE40.json", """{ "name": "DE40", "tickSize": 0.1, "pointValue": 1, "rthOpen": "09:00", "rthClose": "17:30", "sessionTimeZone": "Europe/Berlin", "dataKind": "quotes" }""");
        t.Write("instruments/EURUSD.json", """{ "name": "EURUSD", "tickSize": 0.00001, "pointValue": 100000, "allDay": true, "dataKind": "quotes", "dataDir": "D:/fx/eurusd" }""");
        Assert.Empty(InstrumentCatalog.LoadAndRegister(t.Dir));
        var de = Instrument.Find("DE40")!;
        Assert.Equal(new TimeSpan(3, 0, 0), de.RthOpen);       // 09:00 Berlin (CET) = 03:00 NY (EST)
        Assert.Equal(new TimeSpan(11, 30, 0), de.RthClose);
        var fx = Instrument.Find("EURUSD")!;
        Assert.Equal(TimeSpan.Zero, fx.RthOpen);
        Assert.Equal(TimeSpan.FromDays(1), fx.RthClose);
        Assert.Equal(Path.GetFullPath("D:/fx/eurusd"), fx.TicksDir);
    }

    [Theory]
    [InlineData("""{ "name": "bad name!", "tickSize": 0.25, "pointValue": 20 }""", "name")]
    [InlineData("""{ "name": "X1", "tickSize": 0, "pointValue": 20 }""", "tickSize")]
    [InlineData("""{ "name": "X1", "tickSize": 0.1, "pointValue": -1 }""", "pointValue")]
    [InlineData("""{ "name": "X1", "tickSize": 0.1, "pointValue": 1, "dataKind": "bars" }""", "dataKind")]
    [InlineData("""{ "name": "X1", "tickSize": 0.1, "pointValue": 1, "sessionTimeZone": "Mars/Base" }""", "sessionTimeZone")]
    [InlineData("""{ "name": "X1", "tickSize": 0.1, "pointValue": 1, "rthOpen": "25:00" }""", "rthOpen")]
    [InlineData("""{ "name": "X1", "tickSize": 0.1, "pointValue": 1, "commission": -2 }""", "commission")]
    [InlineData("""{ not json""", "")]
    public void Bad_Files_Are_Skipped_With_Readable_Error(string json, string field)
    {
        using var t = new TempData();
        t.Write("instruments/bad.json", json);
        t.Write("instruments/ok.json", """{ "name": "OK1", "tickSize": 0.1, "pointValue": 1 }""");
        var errors = InstrumentCatalog.LoadAndRegister(t.Dir);
        var e = Assert.Single(errors);
        Assert.StartsWith("bad.json: ", e);
        Assert.Contains(field, e);
        Assert.NotNull(Instrument.Find("OK1"));
        Assert.Equal(4, Instrument.All.Count);
    }

    [Fact]
    public void Save_Validates_And_Registers()
    {
        using var t = new TempData();
        Assert.NotNull(InstrumentCatalog.Save(t.Dir, new InstrumentDef { Name = "MGC", TickSize = 0.1, PointValue = 10 }));
        Assert.False(Directory.Exists(InstrumentCatalog.Dir(t.Dir)));
        Assert.Null(InstrumentCatalog.Save(t.Dir, new InstrumentDef { Name = "BTCUSD", TickSize = 0.1, PointValue = 1, AllDay = true, DataKind = "quotes" }));
        Assert.True(File.Exists(Path.Combine(t.Dir, "instruments", "BTCUSD.json")));
        Assert.NotNull(Instrument.Find("BTCUSD"));
        Assert.Equal("quotes", InstrumentCatalog.Read(t.Dir, "BTCUSD")!.DataKind);
    }

    [Fact]
    public void Clean_User_Sees_No_Builtins_And_Imports_Mes_With_Preset()
    {
        using var t = new TempData();
        Instrument.SetBuiltinWithData([]);
        Assert.Empty(Instrument.All);
        Assert.Empty(Contracts.All);
        Assert.Null(Instrument.Find("NQ"));                       // alias NQ→MNQ tylko, gdy MNQ jest na liście
        var mes = InstrumentCatalog.Preset("mes")!;
        Assert.Equal(("MES", 0.25, 5.0, "09:30", "16:00"), (mes.Name, mes.TickSize, mes.PointValue, mes.RthOpen, mes.RthClose));
        Assert.Null(InstrumentCatalog.Save(t.Dir, mes));            // nazwa MES już nie jest zastrzeżona
        Assert.Null(InstrumentCatalog.Save(t.Dir, InstrumentCatalog.Preset("MNQ")!));
        Assert.Equal(["MES", "MNQ"], Instrument.All.Select(i => i.UiName));
        Assert.True(Instrument.Find("MNQ")!.IsUser);
        var c = Contracts.Get("MES");
        Assert.Equal(("MES", 5.0), (c.Underlying, c.PointValue));
        Assert.Equal(["MNQ"], Contracts.ForUnderlying("MNQ").Select(x => x.Symbol));   // bez wbudowanego NQ (brak archiwum)
        Assert.Null(InstrumentCatalog.Preset("XAUUSD"));
    }

    [Fact]
    public void Archive_Builtin_Stays_And_Own_Mes_Takes_The_Mes_Symbol()
    {
        using var t = new TempData();
        Instrument.SetBuiltinWithData([Instrument.Es]);
        Assert.Equal(["ES"], Instrument.All.Select(i => i.UiName));
        Assert.Equal(["MES", "ES"], Contracts.ForUnderlying("ES").Select(x => x.Symbol));
        Assert.NotNull(InstrumentCatalog.Save(t.Dir, InstrumentCatalog.Preset("ES")!));   // ES ma dane w archiwum — własny ES by go przykrył
        Assert.Null(InstrumentCatalog.Save(t.Dir, InstrumentCatalog.Preset("MES")!));
        Assert.Equal(["ES", "MES"], Instrument.All.Select(i => i.UiName));
        Assert.Equal(["ES"], Contracts.ForUnderlying("ES").Select(x => x.Symbol));
        Assert.Equal("MES", Contracts.Get("MES").Underlying);
    }

    [Fact]
    public void Empty_Data_Folder_Starts_Without_Errors()
    {
        using var t = new TempData();
        Assert.Empty(InstrumentCatalog.LoadAndRegister(t.Dir));   // brak instruments/
        Assert.Equal(3, Instrument.All.Count);
        // archiwum Kacpra nie istnieje → korzeń = <data>; wbudowane bez plików dają puste dane, nie wyjątek
        var root = ArchivePaths.Resolve(null, null, t.Dir, _ => false);
        Assert.Equal(Path.GetFullPath(t.Dir), root);
        var svc = new ChartDataService(root, Path.Combine(t.Dir, "cache"));
        foreach (var i in Instrument.All)
        {
            Assert.Empty(svc.LoadM1(i));
            Assert.Empty(svc.TradingDays(i));
        }
        Assert.Empty(new TickDayStore(root, Instrument.Es).Days);
    }

    [Fact]
    public void Archive_Default_Kept_When_It_Exists()
    {
        if (ArchivePaths.DefaultArchiveRoot.Length == 0) return;   // wersja publiczna: bez wbudowanego archiwum
        Assert.Equal(Path.GetFullPath(ArchivePaths.DefaultArchiveRoot), ArchivePaths.Resolve(null, null, "C:/d", _ => true));
        Assert.Equal(Path.GetFullPath("C:/own"), ArchivePaths.Resolve(null, "C:/own", "C:/d", _ => false));
        Assert.Equal(Path.GetFullPath("C:/cli"), ArchivePaths.Resolve("C:/cli", "C:/own", "C:/d", _ => false));
        Assert.Equal(Path.GetFullPath(ArchivePaths.DefaultArchiveRoot), ArchivePaths.Resolve(null, null));   // stare wywołanie: jak dziś
    }
}
