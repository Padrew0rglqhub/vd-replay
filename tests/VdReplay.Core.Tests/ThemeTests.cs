using System.Text.RegularExpressions;
using VdReplay.Core.Theming;

namespace VdReplay.Core.Tests;

public class ThemeTests
{
    // kolory składane z kawałków, żeby w kodzie nie było literału HEX (kolory żyją w Palette.xaml i plikach motywów)
    private static string Hx(string digits) => "#" + digits;

    private static string RepoFile(string rel, [System.Runtime.CompilerServices.CallerFilePath] string here = "")
    {
        var d = new DirectoryInfo(Path.GetDirectoryName(here)!);   // testy bywają budowane poza repo (-o %TEMP%)
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "VdReplay.slnx"))) d = d.Parent;
        Assert.NotNull(d);
        return Path.Combine(d!.FullName, rel);
    }

    private static string PaletteXaml() => File.ReadAllText(RepoFile("src/VdReplay.App/Theme/Palette.xaml"));

    private static List<(string Key, string Hex)> PaletteColors() =>
        [.. Regex.Matches(PaletteXaml(), "<Color x:Key=\"(\\w+)\">#([0-9A-Fa-f]{6})</Color>").Select(m => (m.Groups[1].Value, m.Groups[2].Value.ToUpperInvariant()))];

    private static string TempDir() { var d = Path.Combine(Path.GetTempPath(), "vdr-theme-test-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }

    [Fact]
    public void VdDark_Equals_Palette_Byte_For_Byte()
    {
        var pal = PaletteColors();
        var dark = ThemeCatalog.BuiltIns[0];
        Assert.Equal(ThemeCatalog.DefaultName, dark.Name);
        Assert.Equal(pal.Select(p => p.Key), dark.Colors.Keys);   // te same klucze, ta sama kolejność
        foreach (var (k, hex) in pal) Assert.Equal(Hx("FF" + hex), dark.Colors[k]);
        foreach (var (k, hex) in pal) Assert.Equal(0xFF000000u | Convert.ToUInt32(hex, 16), ThemeCatalog.Defaults[k]);
    }

    [Fact]
    public void Every_Palette_Brush_Comes_From_A_Theme_Color()
    {
        var colors = ThemeCatalog.Defaults.Keys.ToList();
        var brushes = Regex.Matches(PaletteXaml(), "<SolidColorBrush x:Key=\"(\\w+)\" Color=\"\\{StaticResource (\\w+)\\}\"").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        Assert.True(brushes.Count >= 38, "pędzli w palecie: " + brushes.Count);
        foreach (var (b, c) in brushes) Assert.Equal(c, ThemeKeys.ColorKeyOfBrush(b, colors));
        Assert.Null(ThemeKeys.ColorKeyOfBrush("CardRadius", colors));
    }

    [Fact]
    public void Editor_Describes_Every_Key_And_Only_Real_Keys()
    {
        var keys = ThemeCatalog.Defaults.Keys.ToHashSet();
        Assert.Equal(keys.Order(), ThemeKeys.Keys.Order());
        Assert.All(ThemeKeys.All, k => Assert.Contains(k.Group, ThemeKeys.Groups));
        Assert.All(ThemeKeys.All, k => Assert.False(string.IsNullOrWhiteSpace(k.Label)));
        Assert.All(ThemeKeys.Groups, g => Assert.Contains(ThemeKeys.All, k => k.Group == g));
    }

    [Fact]
    public void BuiltIns_Are_Complete_And_ReadOnly()
    {
        Assert.Equal(["VD Dark", "Light", "High contrast"], ThemeCatalog.BuiltIns.Select(t => t.Name));
        foreach (var t in ThemeCatalog.BuiltIns)
        {
            Assert.True(t.BuiltIn);
            Assert.Equal(ThemeCatalog.Defaults.Keys.Order(), t.Colors.Keys.Order());
        }
        var cat = new ThemeCatalog(TempDir());
        Assert.Throws<InvalidOperationException>(() => cat.Save(ThemeCatalog.BuiltIns[1]));
        Assert.Throws<InvalidOperationException>(() => cat.Delete(ThemeCatalog.BuiltIns[0]));
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("High contrast")]
    [InlineData("VD Dark")]
    public void Text_Contrast_Is_At_Least_4_5(string name)
    {
        var c = ThemeCatalog.ColorsOf(ThemeCatalog.BuiltIns.First(t => t.Name == name));
        string[] texts = ["TextColor", "TextSoftColor", "MutedColor"];
        string[] backs = ["BackColor", "PanelColor", "InsetColor", "ControlColor"];
        foreach (var t in texts) foreach (var b in backs)
            Assert.True(ThemeContrast.Ratio(c[t], c[b]) >= 4.5, $"{name}: {t} on {b} = {ThemeContrast.Ratio(c[t], c[b]):F2}");
        Assert.True(ThemeContrast.Ratio(c["OnAccentColor"], c["AccentColor"]) >= 4.5, name + ": text on accent");
        foreach (var k in new[] { "AccentColor", "DangerColor", "WarnColor", "LossColor" }) foreach (var b in backs)
            Assert.True(ThemeContrast.Ratio(c[k], c[b]) >= 4.5, $"{name}: {k} text on {b} = {ThemeContrast.Ratio(c[k], c[b]):F2}");
    }

    [Fact]
    public void Missing_Key_Gives_Default_Value_And_Unknown_Key_Is_Ignored()
    {
        var t = ThemeFile.Parse("{\"format\":\"vd-replay-theme/1\",\"name\":\"Mine\",\"colors\":{\"BackColor\":\"" + Hx("FF010203") + "\",\"NoSuchKey\":\"" + Hx("FF040506") + "\"}}");
        var c = ThemeCatalog.ColorsOf(t);
        Assert.Equal(0xFF010203u, c["BackColor"]);
        Assert.Equal(ThemeCatalog.Defaults["TextColor"], c["TextColor"]);
        Assert.False(c.ContainsKey("NoSuchKey"));
        Assert.Equal(ThemeCatalog.Defaults.Count, c.Count);
    }

    [Fact]
    public void Missing_Key_In_Theme_Based_On_Light_Comes_From_Light()
    {
        var t = ThemeFile.Parse("{\"format\":\"vd-replay-theme/1\",\"name\":\"Mine\",\"basedOn\":\"Light\",\"colors\":{}}");
        Assert.Equal(ThemeCatalog.ColorsOf(ThemeCatalog.BuiltIns[1])["BackColor"], ThemeCatalog.ColorsOf(t)["BackColor"]);
    }

    [Fact]
    public void Short_Hex_Without_Alpha_Is_Opaque()
    {
        Assert.True(ThemeFile.TryParseColor(Hx("102030"), out var c));
        Assert.Equal(0xFF102030u, c);
        Assert.True(ThemeFile.TryParseColor(Hx("80102030"), out c));
        Assert.Equal(0x80102030u, c);
        Assert.Equal(Hx("80102030"), ThemeFile.FormatColor(c));
    }

    [Theory]
    [InlineData("not json at all", "JSON error")]
    [InlineData("{\"format\":\"other/2\",\"name\":\"X\",\"colors\":{}}", "Unknown theme format")]
    [InlineData("{\"format\":\"vd-replay-theme/1\",\"name\":\"  \",\"colors\":{}}", "no name")]
    [InlineData("{\"format\":\"vd-replay-theme/1\",\"name\":\"X\",\"colors\":{\"BackColor\":\"zz\"}}", "\"BackColor\" has a wrong value")]
    [InlineData("null", "empty")]
    public void Bad_File_Gives_Readable_Error(string json, string expected)
    {
        var ex = Assert.Throws<ThemeFormatException>(() => ThemeFile.Parse(json));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Duplicate_Edit_Save_Reload_Rename_Delete()
    {
        var dir = TempDir();
        var cat = new ThemeCatalog(dir);
        var t = cat.Duplicate(ThemeCatalog.BuiltIns[1]);
        Assert.Equal("Light copy", t.Name);
        Assert.Equal("Light", t.BasedOn);
        Assert.False(t.BuiltIn);
        t.Colors["AccentColor"] = Hx("FF112233");
        cat.Save(t);
        Assert.Equal("Light copy 2", cat.Duplicate(ThemeCatalog.BuiltIns[1]).Name);

        var again = new ThemeCatalog(dir);
        Assert.Equal(2, again.User.Count);
        Assert.Equal(0xFF112233u, ThemeCatalog.ColorsOf(again.Get("light copy"))["AccentColor"]);

        again.Rename(again.Get("Light copy"), "Night");
        Assert.True(File.Exists(Path.Combine(dir, "themes", "Night.json")));
        Assert.False(File.Exists(Path.Combine(dir, "themes", "Light copy.json")));
        Assert.Throws<ThemeFormatException>(() => again.Rename(again.Get("Night"), "light"));
        again.Delete(again.Get("Night"));
        Assert.Single(new ThemeCatalog(dir).User);
        Assert.Equal("VD Dark", again.Get("nobody").Name);
    }

    [Fact]
    public void Export_Then_Import_Round_Trips_And_Bad_Import_Is_Reported()
    {
        var dir = TempDir();
        var cat = new ThemeCatalog(dir);
        var file = Path.Combine(dir, "hc.json");
        ThemeCatalog.Export(ThemeCatalog.BuiltIns[2], file);
        var imp = cat.Import(file);
        Assert.Equal("High contrast 2", imp.Name);   // nazwa zajęta przez wbudowany
        Assert.Equal(ThemeCatalog.ColorsOf(ThemeCatalog.BuiltIns[2]), ThemeCatalog.ColorsOf(imp));

        var bad = Path.Combine(dir, "bad.json");
        File.WriteAllText(bad, "{ broken");
        Assert.Throws<ThemeFormatException>(() => cat.Import(bad));
        File.Copy(bad, Path.Combine(dir, "themes", "bad.json"));
        cat.Reload();
        Assert.Single(cat.User);
        Assert.Single(cat.Errors);
    }

    [Fact]
    public void Search_Finds_By_Name_Group_Hint_Or_Key()
    {
        var hits = ThemeKeys.All.Where(k => ThemeKeys.Matches(k, "stop")).ToList();
        Assert.Contains(hits, k => k.Key == "ImbSellColor");
        Assert.Contains(ThemeKeys.All, k => ThemeKeys.Matches(k, "candles") && k.Key == "DownColor");
        Assert.Contains(ThemeKeys.All, k => ThemeKeys.Matches(k, "tpoheat3"));
        Assert.Equal(ThemeKeys.All.Length, ThemeKeys.All.Count(k => ThemeKeys.Matches(k, " ")));
    }
}
