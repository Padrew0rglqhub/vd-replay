using System.Text.Json;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>e6e: zrzuty przy trade'ach (nazwy, powiązania, cofnięcie, trades.json /1 i /2) i notatki (per TRADE, przeżywają zapis).</summary>
public class TradeNotebookTests
{
    private static readonly long T0 = (new DateTime(2026, 8, 12, 13, 30, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;
    private const long S = 1_000_000L;

    /// <summary>Broker z jednym TRADE na 3 kontrakty: wejście w T0, dwa częściowe zamknięcia (1 + 1) i reszta na TP.</summary>
    private static (SimAccount Acc, SimBroker B) ThreePartials()
    {
        var acc = new SimAccount { Commission = 0.5 };
        var b = new SimBroker(acc.Spec, acc.StartBalance);
        b.SetMark("MNQ", 20000, T0);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 3, sl: 19990, tp: 20030);
        var id = b.Trades[0].Id;
        b.OnTick("MNQ", T0 + 60 * S, 20010); b.SetClock(T0 + 60 * S); b.CloseTrade(id, 1);
        b.OnTick("MNQ", T0 + 120 * S, 20020); b.SetClock(T0 + 120 * S); b.CloseTrade(id, 1);
        b.OnTick("MNQ", T0 + 180 * S, 20030);
        return (acc, b);
    }

    private static void Touch(string dir, ShotRecord s)
    {
        var p = TradeNotebook.FullPath(dir, s);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, [1, 2, 3]);
    }

    [Fact]
    public void Shot_Names_Carry_Trade_Ref_Kind_And_Window()
    {
        Assert.Equal("t3-f2-entry.png", TradeNotebook.ShotName("t3", "f2", ShotRecord.Entry, 0));
        Assert.Equal("t3-c5-exit-w2.png", TradeNotebook.ShotName("t3", "c5", ShotRecord.ExitKind, 1));
        Assert.Equal("session-m1-manual.png", TradeNotebook.ShotName(null, "m1", ShotRecord.Manual, 0));
        var nb = new TradeNotebook();
        var r = nb.AddShot("t3", "f2", ShotRecord.Entry, 0, T0);
        Assert.Equal("shots/t3-f2-entry.png", r.File);
        nb.AddShot("t3", "f2", ShotRecord.Entry, 0, T0);   // ten sam plik = jeden wpis
        Assert.Single(nb.Shots);
        Assert.Equal("m1", nb.NextManualRef());
        Assert.Equal("m2", nb.NextManualRef());
    }

    [Fact]
    public void Shots_Link_To_Trade_And_Export_Per_Row()
    {
        var (acc, b) = ThreePartials();
        var tid = b.History[0].TradeId;
        var nb = new TradeNotebook();
        var entry = b.Fills.First(f => f.IsEntry);
        nb.AddShot(tid, entry.Id, ShotRecord.Entry, 0, entry.TimeUs);
        nb.AddShot(tid, entry.Id, ShotRecord.Entry, 1, entry.TimeUs);
        foreach (var h in b.History) nb.AddShot(tid, h.Id, ShotRecord.ExitKind, 0, h.ExitUs);
        nb.AddShot(null, nb.NextManualRef(), ShotRecord.Manual, 0, T0 - 10 * S);
        Assert.All(nb.Shots, s => Assert.True(TradeNotebook.IsAlive(s, b)));

        var ex = SimStore.Export(acc, b, "id", "name", nb);
        Assert.Equal("vd-replay-trades/2", ex.Format);
        Assert.Equal(3, ex.Trades.Count);
        Assert.All(ex.Trades, r => Assert.Equal(5, r.Shots.Count));                      // 2 wejścia (okna) + 3 wyjścia — cały TRADE
        Assert.Equal(["entry", "entry", "exit", "exit", "exit"], ex.Trades[0].Shots.Select(s => s.Kind));
        Assert.Equal("shots/" + tid + "-" + entry.Id + "-entry-w2.png", ex.Trades[0].Shots[1].File);
        Assert.Equal("2026-08-12T13:30:00.000Z", ex.Trades[0].Shots[0].Utc);
        Assert.Equal("2026-08-12T15:30:00.000+02:00", ex.Trades[0].Shots[0].Pl);
        Assert.Single(ex.Session.Shots);
        Assert.Equal("manual", ex.Session.Shots[0].Kind);
    }

    [Fact]
    public void Rewind_Removes_Shots_Notes_And_Files_Of_Vanished_Trades()
    {
        using var tmp = new TempDir();
        var (_, b) = ThreePartials();
        var tid = b.History[0].TradeId;
        var nb = new TradeNotebook();
        var entry = b.Fills.First(f => f.IsEntry);
        var keep = new List<ShotRecord> { nb.AddShot(tid, entry.Id, ShotRecord.Entry, 0, entry.TimeUs), nb.AddShot(tid, b.History[0].Id, ShotRecord.ExitKind, 0, b.History[0].ExitUs) };
        var gone = new List<ShotRecord> { nb.AddShot(tid, b.History[1].Id, ShotRecord.ExitKind, 0, b.History[1].ExitUs), nb.AddShot(tid, b.History[2].Id, ShotRecord.ExitKind, 0, b.History[2].ExitUs) };
        var session = nb.AddShot(null, nb.NextManualRef(), ShotRecord.Manual, 0, T0 + 150 * S);
        foreach (var s in nb.Shots) Touch(tmp.Path, s);
        File.WriteAllBytes(Path.Combine(tmp.Path, "shots", "t99-f1-entry.png"), [0]);   // sierota bez wpisu
        nb.SetNote(tid, "partial plan");

        // cofnięcie między pierwszym a drugim częściowym zamknięciem: trade żyje, dwa wyjścia znikają
        b.Rewind(T0 + 90 * S);
        var removed = nb.Prune(b, tmp.Path);
        Assert.Equal(gone.Select(g => g.File).Order(), removed.Order());
        Assert.Equal(keep.Append(session).Select(s => s.File).Order(), nb.Shots.Select(s => s.File).Order());
        Assert.All(gone, g => Assert.False(File.Exists(TradeNotebook.FullPath(tmp.Path, g))));
        Assert.All(keep, k => Assert.True(File.Exists(TradeNotebook.FullPath(tmp.Path, k))));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "shots", "t99-f1-entry.png")));
        Assert.Equal("partial plan", nb.NoteOf(tid));

        // cofnięcie przed wejście: trade nie istnieje — znikają jego zrzuty i notatka; zrzut sesji zostaje
        b.Rewind(T0 - 1);
        nb.Prune(b, tmp.Path);
        Assert.Equal([session.File], nb.Shots.Select(s => s.File));
        Assert.False(nb.HasNote(tid));
        Assert.Equal(["session-m1-manual.png"], Directory.EnumerateFiles(Path.Combine(tmp.Path, "shots")).Select(Path.GetFileName));
        Assert.DoesNotContain(SimStore.Export(new SimAccount(), b, "", "", nb).Trades, r => r.TradeId == tid);
    }

    [Fact]
    public void Reads_Trades_Json_V1_And_V2()
    {
        using var tmp = new TempDir();
        var (acc, b) = ThreePartials();
        var tid = b.History[0].TradeId;
        var nb = new TradeNotebook { SessionNote = "Asia quiet" };
        nb.SetNote(tid, "scaled out");
        nb.AddShot(tid, b.History[0].Id, ShotRecord.ExitKind, 0, b.History[0].ExitUs);
        SimStore.Save(tmp.Path, acc, b, "id2", "v2", nb);
        var v2 = SimStore.LoadExport(tmp.Path)!;
        Assert.Equal(SimStore.TradesFormat, v2.Format);
        Assert.Equal("Asia quiet", v2.Session.Note);
        Assert.All(v2.Trades, r => Assert.Equal("scaled out", r.Note));
        Assert.Equal("exit", v2.Trades[0].Shots.Single().Kind);

        // stary eksport /1: bez note i shots — czyta się z pustymi polami
        var path = Path.Combine(tmp.Path, SimStore.TradesFile);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        node["format"] = SimStore.TradesFormatV1;
        node["session"]!.AsObject().Remove("note"); node["session"]!.AsObject().Remove("shots");
        foreach (var t in node["trades"]!.AsArray()) { t!.AsObject().Remove("note"); t.AsObject().Remove("shots"); }
        File.WriteAllText(path, node.ToJsonString());
        var v1 = SimStore.LoadExport(tmp.Path)!;
        Assert.Equal(SimStore.TradesFormatV1, v1.Format);
        Assert.Equal(3, v1.Trades.Count);
        Assert.All(v1.Trades, r => { Assert.Empty(r.Shots); Assert.Equal("", r.Note); });
        Assert.Equal("", v1.Session.Note);
        Assert.Equal(tid, v1.Trades[0].TradeId);

        File.WriteAllText(path, """{ "format": "other/9", "trades": [] }""");
        Assert.Null(SimStore.LoadExport(tmp.Path));
    }

    [Fact]
    public void Old_Sim_Json_Without_Notebook_Loads_Empty()
    {
        using var tmp = new TempDir();
        var (acc, b) = ThreePartials();
        SimStore.Save(tmp.Path, acc, b);
        var p = Path.Combine(tmp.Path, SimStore.SimFile);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p))!;
        node.AsObject().Remove("Notebook");
        File.WriteAllText(p, node.ToJsonString());
        var l = SimStore.Load(tmp.Path)!;
        Assert.NotNull(l.Notebook);
        Assert.Empty(l.Notebook.Shots);
        Assert.Equal("", l.Notebook.SessionNote);
    }

    [Fact]
    public void Notes_Survive_Save_And_Load_Of_Session()
    {
        using var tmp = new TempDir();
        var (acc, b) = ThreePartials();
        var tid = b.History[0].TradeId;
        var nb = new TradeNotebook();
        nb.SetNote(tid, "line 1\nline 2 — ąę");
        nb.SetSessionNote("session idea");
        nb.AddShot(tid, b.History[2].Id, ShotRecord.ExitKind, 0, b.History[2].ExitUs);
        nb.NextManualRef();
        SimStore.Save(tmp.Path, acc, b, "id", "n", nb);

        var l = SimStore.Load(tmp.Path)!;
        Assert.Equal("line 1\nline 2 — ąę", l.Notebook.NoteOf(tid));
        Assert.Equal("session idea", l.Notebook.SessionNote);
        Assert.Single(l.Notebook.Shots);
        Assert.Equal("m2", l.Notebook.NextManualRef());   // numeracja ręcznych zrzutów ciągnie się dalej
        Assert.DoesNotContain("\"Version\"", File.ReadAllText(Path.Combine(tmp.Path, SimStore.SimFile)).Split("\"Notebook\"")[1]);
    }

    [Fact]
    public void Partial_Closes_Share_One_Note()
    {
        var (acc, b) = ThreePartials();
        Assert.Equal(3, b.History.Count);
        Assert.Single(b.History.Select(h => h.TradeId).Distinct());
        var nb = new TradeNotebook();
        Assert.True(nb.SetNote(b.History[1].TradeId, "same for all"));
        Assert.False(nb.SetNote(b.History[2].TradeId, "same for all"));   // bez zmian
        Assert.All(b.History, h => Assert.Equal("same for all", nb.NoteOf(h.TradeId)));
        var ex = SimStore.Export(acc, b, "", "", nb);
        Assert.All(ex.Trades, r => Assert.Equal("same for all", r.Note));
        Assert.True(nb.SetNote(b.History[0].TradeId, ""));                 // pusta = usunięta
        Assert.False(nb.HasNote(b.History[0].TradeId));
        Assert.Empty(nb.Notes);
    }

    [Fact]
    public void Export_Json_Has_Shots_And_Note_Fields()
    {
        var (acc, b) = ThreePartials();
        var json = JsonSerializer.Serialize(SimStore.Export(acc, b, "", "", null), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        using var doc = JsonDocument.Parse(json);
        var row = doc.RootElement.GetProperty("trades")[0];
        Assert.Equal(JsonValueKind.Array, row.GetProperty("shots").ValueKind);
        Assert.Equal("", row.GetProperty("note").GetString());
        Assert.Equal("", doc.RootElement.GetProperty("session").GetProperty("note").GetString());
    }
}
