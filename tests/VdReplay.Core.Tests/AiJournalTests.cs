using VdReplay.Core.Ai;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>e6f C: rozmowy AI journal (zapis, cofnięcie), aiSummary w trades.json /2, prompty, podsumowanie i profil z odpowiedzi.</summary>
public class AiJournalTests
{
    private static readonly long T0 = (new DateTime(2026, 8, 12, 13, 30, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;
    private const long S = 1_000_000L;

    private static SimBroker OneTrade(out string tid)
    {
        var acc = new SimAccount();
        var b = new SimBroker(acc.Spec, acc.StartBalance);
        b.SetMark("NQ", 20000, T0);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 2, sl: 19990, tp: 20030);
        tid = b.Trades[0].Id;
        b.OnTick("NQ", T0 + 60 * S, 20010); b.SetClock(T0 + 60 * S); b.CloseTrade(tid, 1);
        b.OnTick("NQ", T0 + 120 * S, 20030);
        return b;
    }

    [Fact]
    public void Chat_save_load_and_rewind_removes_it_with_summary()
    {
        using var tmp = new TempDir();
        var b = OneTrade(out var tid);
        var nb = new TradeNotebook();
        var chat = new AiChat { TradeId = tid };
        chat.Add("user", "TRADE DATA", hidden: true, shots: ["shots/x.png"]);
        chat.Add("assistant", "Why this zone?");
        var path = AiChatStore.PathOf(tmp.Path, tid);
        AiChatStore.Save(path, chat);
        var back = AiChatStore.Load(path)!;
        Assert.Equal(2, back.Turns.Count);
        Assert.True(back.Turns[0].Hidden);
        Assert.Equal(["shots/x.png"], back.Turns[0].Shots);
        Assert.Equal("Why this zone?", back.LastAssistant);
        Assert.EndsWith(Path.Combine("ai", tid + ".json"), path);

        Assert.True(nb.SetAiSummary(tid, "Why: PDL\nHow: rejected\nWhen: delta flip"));
        Assert.False(nb.SetAiSummary(tid, "Why: PDL\nHow: rejected\nWhen: delta flip"));
        AiChatStore.Save(AiChatStore.PathOf(tmp.Path, "t99"), new AiChat { TradeId = "t99" });   // sierota

        nb.Prune(b, tmp.Path);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(AiChatStore.PathOf(tmp.Path, "t99")));
        Assert.NotNull(nb.AiSummaryOf(tid));

        b.Rewind(T0 - 1);   // przed wejściem: trade znika
        nb.Prune(b, tmp.Path);
        Assert.False(File.Exists(path));
        Assert.Null(nb.AiSummaryOf(tid));
    }

    [Fact]
    public void Trades_json_carries_optional_ai_summary_and_reads_old_files()
    {
        using var tmp = new TempDir();
        var b = OneTrade(out var tid);
        var nb = new TradeNotebook();
        var acc = new SimAccount();
        SimStore.Save(tmp.Path, acc, b, "s1", "S", nb);
        var plain = SimStore.LoadExport(tmp.Path)!;
        Assert.Equal(SimStore.TradesFormat, plain.Format);
        Assert.All(plain.Trades, r => Assert.Null(r.AiSummary));

        nb.SetAiSummary(tid, "Why: VAL\nHow: stall\nWhen: absorption");
        SimStore.Save(tmp.Path, acc, b, "s1", "S", nb);
        var text = File.ReadAllText(Path.Combine(tmp.Path, SimStore.TradesFile));
        Assert.Contains("\"aiSummary\"", text);
        var ex = SimStore.LoadExport(tmp.Path)!;
        Assert.All(ex.Trades.Where(r => r.TradeId == tid), r => Assert.StartsWith("Why: VAL", r.AiSummary));
        Assert.Equal("Why: VAL\nHow: stall\nWhen: absorption", SimStore.Load(tmp.Path)!.Notebook.AiSummaryOf(tid));

        // stary plik /2 bez pola aiSummary i sim.json bez AiSummaries
        File.WriteAllText(Path.Combine(tmp.Path, SimStore.TradesFile), text.Replace("\"aiSummary\"", "\"somethingElse\""));
        Assert.All(SimStore.LoadExport(tmp.Path)!.Trades, r => Assert.Null(r.AiSummary));
        var sim = Path.Combine(tmp.Path, SimStore.SimFile);
        File.WriteAllText(sim, File.ReadAllText(sim).Replace("\"AiSummaries\"", "\"Other\""));
        Assert.Empty(SimStore.Load(tmp.Path)!.Notebook.AiSummaries);
    }

    [Fact]
    public void Summary_profile_and_note_insert()
    {
        Assert.Null(JournalPrompts.After("no marker", JournalPrompts.SummaryMarker));
        Assert.Equal("Why: a\nHow: b\nWhen: c", JournalPrompts.After("Thanks.\n\nSUMMARY:\nWhy: a\nHow: b\nWhen: c", JournalPrompts.SummaryMarker));
        Assert.Equal("Style: scalper", JournalPrompts.After("ok\n```\nProfile:\nStyle: scalper\n```", JournalPrompts.ProfileMarker));

        var chat = new AiChat();
        chat.Add("user", "x"); chat.Add("assistant", "SUMMARY: Why: 1"); chat.Add("user", "fix"); chat.Add("assistant", "SUMMARY:\nWhy: 2");
        Assert.Equal("Why: 2", JournalPrompts.Summary(chat));

        Assert.Equal("AI journal:\nWhy: 2", JournalPrompts.AppendToNote("", "Why: 2"));
        var note = JournalPrompts.AppendToNote("my own text", "Why: 2");
        Assert.Equal("my own text\n\nAI journal:\nWhy: 2", note);
        Assert.Equal(note, JournalPrompts.AppendToNote(note, "Why: 2"));   // drugi klik nie dubluje

        Assert.Contains("COLLABORATION PROFILE\nStyle: scalper", JournalPrompts.TradeSystem(JournalPrompts.DefaultJournalPrompt, "Style: scalper"));
        Assert.Contains("(empty", JournalPrompts.TradeSystem("P", " "));
        Assert.DoesNotContain("Trader", JournalPrompts.DefaultJournalPrompt + JournalPrompts.OnboardingPrompt);
        Assert.Contains("WHY", JournalPrompts.OnboardingPrompt);
        Assert.Contains("PROFILE:", JournalPrompts.OnboardingPrompt);
        Assert.Contains("SUMMARY:", JournalPrompts.DefaultJournalPrompt);
    }

    [Fact]
    public void Trade_facts_text()
    {
        var b = OneTrade(out var tid);
        var rows = b.History.Where(h => h.TradeId == tid).Select(h => TradeRow.Of(h, b.Spec(h.Symbol))).ToList();
        var f = JournalPrompts.TradeFacts(rows, "Still open: MNQ long 1 @ 20000", "waited for PDL", 0, 2);
        Assert.Contains("Symbol: MNQ (MNQ), side: long", f);
        Assert.Contains("Entry: 20000 at 2026-08-12 15:30:00", f);
        Assert.Contains("Initial stop: 19990", f);
        Assert.Contains("Still open", f);
        Assert.Contains("Trader's note so far: waited for PDL", f);
        Assert.Contains("not sent", f);
        Assert.Contains("Screenshots attached: 2", JournalPrompts.TradeFacts(rows, null, "", 2, 2));
    }
}
