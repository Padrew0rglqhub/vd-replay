using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

public class PowerPresetTests
{
    private static PowerPreset P(string name, string? inst, PresetSession s) => new() { Name = name, Instrument = inst, Session = s };

    private static PowerPresetBook Book(params PowerPreset[] ps)
    {
        var b = new PowerPresetBook { Presets = [new PowerPreset { Name = "Default", IsDefault = true }, .. ps] };
        b.Normalize();
        return b;
    }

    [Fact]
    public void Pick_Prefers_Instrument_And_Session_Then_Instrument_Then_Session_Then_Default()
    {
        var both = P("NQ ETH", "MNQ", PresetSession.Eth);
        var inst = P("MNQ", "MNQ", PresetSession.Any);
        var sess = P("RTH", null, PresetSession.Rth);
        var b = Book(sess, inst, both);
        Assert.Same(both, b.Pick("MNQ", false));
        Assert.Same(inst, b.Pick("MNQ", true));   // NQ RTH: instrument beats session-only
        Assert.Same(sess, b.Pick("ES", true));
        Assert.Same(b.Default, b.Pick("ES", false));
    }

    [Fact]
    public void Pick_Ignores_Unassigned_Presets_And_Matches_Instrument_Case_Insensitively()
    {
        var loose = P("Loose", null, PresetSession.Any);
        var mgc = P("MGC", "mgc", PresetSession.Any);
        var b = Book(loose, mgc);
        Assert.Same(mgc, b.Pick("MGC", true));
        Assert.Same(b.Default, b.Pick("MNQ", false));
    }

    [Fact]
    public void Pick_Tie_Goes_To_The_Earlier_Preset()
    {
        var a = P("A", "MNQ", PresetSession.Any); var c = P("B", "MNQ", PresetSession.Any);
        Assert.Same(a, Book(a, c).Pick("MNQ", false));
    }

    [Fact]
    public void Default_Always_Exists_First_And_Cannot_Be_Removed()
    {
        var b = new PowerPresetBook { Presets = [P("X", "MNQ", PresetSession.Eth)] };
        b.Normalize();
        Assert.True(b.Default.IsDefault);
        Assert.Equal("X", b.Presets[1].Name);
        Assert.False(b.Remove(b.Default));
        Assert.True(b.Remove(b.Presets[1]));
        Assert.Single(b.Presets);
        var empty = new PowerPresetBook(); empty.Normalize();
        Assert.Single(empty.Presets);
    }

    [Fact]
    public void Default_Is_Not_Assignable_And_Names_Stay_Unique()
    {
        var d = new PowerPreset { Name = "Default", IsDefault = true, Instrument = "MNQ", Session = PresetSession.Rth };
        var b = new PowerPresetBook { Presets = [d, P("a", null, PresetSession.Eth), P("A", null, PresetSession.Rth)] };
        b.Normalize();
        Assert.Null(b.Default.Instrument); Assert.Equal(PresetSession.Any, b.Default.Session);
        Assert.Equal(3, b.Presets.Select(x => x.Name.ToLowerInvariant()).Distinct().Count());
        var added = b.Add("a", new VaSettings());
        Assert.Equal(4, b.Presets.Select(x => x.Name.ToLowerInvariant()).Distinct().Count());
        b.Rename(added, "Default");
        Assert.NotEqual("Default", added.Name);
    }

    [Fact]
    public void Preset_Holds_All_Instances_And_Roundtrips_Through_Json()
    {
        var va = new VaSettings();
        va.Power[0].Enabled = true; va.Power[0].TotalVolume = 250; va.Power[3].Enabled = true; va.Power[3].IntervalSec = 9; va.Power[3].UpColor = "#112233"; va.PowerTable = true;
        var b = Book(); b.Add("NQ ETH", va).Instrument = "MNQ";
        var back = JsonSerializer.Deserialize<PowerPresetBook>(JsonSerializer.Serialize(b))!;
        back.Normalize();
        var p = back.Presets[1];
        Assert.Equal("MNQ", p.Instrument);
        Assert.True(p.Power[0].Enabled); Assert.Equal(250, p.Power[0].TotalVolume);
        Assert.True(p.Power[3].Enabled); Assert.Equal(9, p.Power[3].IntervalSec); Assert.Equal("#112233", p.Power[3].UpColor);
        Assert.True(p.PowerTable);
    }

    [Fact]
    public void ApplyTo_Copies_Into_The_Same_Objects_And_Keeps_History()
    {
        var src = new VaSettings(); src.Power[1].Enabled = true; src.Power[1].TotalVolume = 777; src.PowerTable = true;
        var p = PowerPreset.From("x", src);
        var target = new VaSettings(); var obj = target.Power[1]; var hist = HistorySpan.Weeks(3); obj.History = hist;
        p.ApplyTo(target);
        Assert.Same(obj, target.Power[1]); Assert.Same(hist, obj.History);
        Assert.True(obj.Enabled); Assert.Equal(777, obj.TotalVolume); Assert.True(target.PowerTable);
    }

    [Fact]
    public void CaptureFrom_Reports_Changes_Only_And_Ignores_History()
    {
        var va = new VaSettings();
        var p = PowerPreset.From("x", va);
        va.Power[0].History = HistorySpan.Weeks(2);
        Assert.False(p.CaptureFrom(va));
        va.Power[2].MinTrade = 5;
        Assert.True(p.CaptureFrom(va)); Assert.Equal(5, p.Power[2].MinTrade);
        Assert.False(p.CaptureFrom(va));
        va.PowerTable = true;
        Assert.True(p.CaptureFrom(va)); Assert.True(p.PowerTable);
    }

    [Fact]
    public void Migrate_Makes_First_Chart_The_Default_And_Keeps_Different_Charts_As_Presets()
    {
        var a = new VaSettings(); a.Power[0].Enabled = true; a.Power[0].TotalVolume = 300; a.Power[2].Enabled = true;
        var same = a.Clone();
        var other = new VaSettings(); other.Power[0].Enabled = true; other.Power[0].TotalVolume = 40;
        var b = PowerPresetBook.Migrate([("MNQ", SessionMode.Eth, a), ("MNQ", SessionMode.Rth, same), ("MGC", SessionMode.Rth, other)]);
        Assert.Equal(2, b.Presets.Count);
        Assert.True(b.Default.Power[2].Enabled); Assert.Equal(300, b.Default.Power[0].TotalVolume);
        var mgc = b.Presets[1];
        Assert.Equal("MGC", mgc.Instrument); Assert.Equal(PresetSession.Rth, mgc.Session); Assert.Equal(40, mgc.Power[0].TotalVolume);
        Assert.Same(mgc, b.Pick("MGC", true));
        Assert.Same(b.Default, b.Pick("MNQ", true));
    }

    [Fact]
    public void Migrate_Without_Charts_Gives_Default_Only()
    {
        var b = PowerPresetBook.Migrate([]);
        Assert.Single(b.Presets); Assert.True(b.Default.IsDefault);
    }

    [Fact]
    public void Old_Chart_Json_With_Instances_Still_Loads_Unchanged()
    {
        var va = new VaSettings(); va.Power[4].Enabled = true; va.Power[4].TotalVolume = 1234;
        var back = JsonSerializer.Deserialize<VaSettings>(JsonSerializer.Serialize(va))!; back.Normalize();
        Assert.True(back.Power[4].Enabled); Assert.Equal(1234, back.Power[4].TotalVolume);
        Assert.True(PowerPreset.Same(va.Power, back.Power));
    }
}
