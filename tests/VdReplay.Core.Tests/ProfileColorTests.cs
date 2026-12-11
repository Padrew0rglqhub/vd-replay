using System.Text.Json;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class ProfileColorTests
{
    // kolory składane z kawałków, żeby w kodzie nie było literału HEX (kolory żyją w Palette.xaml i w danych)
    private static string Hx(string digits) => "#" + digits;

    [Theory]
    [InlineData("3366cc", 0x33, 0x66, 0xCC)]
    [InlineData(" 3366CC ", 0x33, 0x66, 0xCC)]
    [InlineData("f0a", 0xFF, 0x00, 0xAA)]
    public void Hex_Parses_With_Or_Without_Hash_Short_Form_And_Any_Case(string digits, int r, int g, int b)
    {
        foreach (var text in new[] { digits, Hx(digits.Trim()) })
        {
            Assert.True(ProfileColor.TryParse(text, out var rr, out var gg, out var bb));
            Assert.Equal((r, g, b), ((int)rr, (int)gg, (int)bb));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("gg0000")]
    [InlineData("#-112233")]
    public void Wrong_Hex_Is_Rejected(string text)
    {
        Assert.False(ProfileColor.TryParse(text, out _, out _, out _));
        Assert.Null(ProfileColor.Normalize(text));
    }

    [Fact]
    public void Normalize_Gives_One_Uppercase_Form() => Assert.Equal(Hx("3366CC"), ProfileColor.Normalize("3366cc"));

    [Fact]
    public void Old_Settings_Without_Color_Keep_The_Default_Look()
    {
        var v = JsonSerializer.Deserialize<VaSettings>("""{"Left":{"Enabled":true},"Steps":[{"Enabled":true,"Value":2}]}""")!;
        v.Normalize();
        Assert.Null(v.Left.Color); Assert.Null(v.Right.Color);
        Assert.All(v.Steps, s => { Assert.Null(s.Color); Assert.Equal(ProfileColor.DefaultOpacity, s.Opacity); });
        Assert.Equal(ProfileColor.DefaultOpacity, v.Left.Opacity);
    }

    [Fact]
    public void Color_And_Opacity_Round_Trip_Per_Instance_Through_The_Chart_Spec()
    {
        var spec = ChartSpec.Of("NQ", "5m", "ETH");
        spec.Va = new VaSettings();
        spec.Va.Steps[0].Color = Hx("3366CC"); spec.Va.Steps[0].Opacity = 55;
        spec.Va.Steps[3].Color = Hx("F5A742");
        spec.Va.Left.Color = Hx("5BE37A"); spec.Va.Right.Color = Hx("FF6B5E"); spec.Va.Right.Opacity = 20;
        var back = JsonSerializer.Deserialize<ChartSpec>(JsonSerializer.Serialize(spec.Clone()))!;
        back.Va!.Normalize();
        Assert.Equal(Hx("3366CC"), back.Va.Steps[0].Color); Assert.Equal(55, back.Va.Steps[0].Opacity);
        Assert.Equal(Hx("F5A742"), back.Va.Steps[3].Color);
        Assert.Null(back.Va.Steps[1].Color); Assert.Null(back.Va.Steps[4].Color);
        Assert.Equal(Hx("5BE37A"), back.Va.Left.Color); Assert.Equal(Hx("FF6B5E"), back.Va.Right.Color); Assert.Equal(20, back.Va.Right.Opacity);
    }

    [Fact]
    public void Broken_Color_And_Opacity_Are_Repaired_On_Normalize()
    {
        var v = JsonSerializer.Deserialize<VaSettings>("""{"Left":{"Color":"nonsense","Opacity":900},"Steps":[{"Color":"3366cc","Opacity":-4}]}""")!;
        v.Normalize();
        Assert.Null(v.Left.Color); Assert.Equal(100, v.Left.Opacity);
        Assert.Equal(Hx("3366CC"), v.Steps[0].Color); Assert.Equal(5, v.Steps[0].Opacity);
    }

    [Fact]
    public void Volume_Indicator_Is_Off_By_Default_And_For_Old_Saved_Charts()
    {
        Assert.False(new IndicatorSettings().Volume);
        var old = JsonSerializer.Deserialize<IndicatorSettings>("""{"Delta":true,"Cvd":false,"DeltaHeight":120}""")!;
        old.Normalize();
        Assert.False(old.Volume); Assert.True(old.Delta);
        var oldSpec = JsonSerializer.Deserialize<ChartSpec>("""{"Symbol":"NQ","Interval":"5m","Mode":"ETH"}""")!;
        Assert.Null(oldSpec.Indicators);   // brak wskaźników = brak słupków wolumenu
    }

    [Fact]
    public void Volume_Indicator_Persists_Per_Chart_And_Survives_Clone()
    {
        var spec = ChartSpec.Of("NQ", "5m", "ETH");
        spec.Indicators = new IndicatorSettings { Volume = true };
        var back = JsonSerializer.Deserialize<ChartSpec>(JsonSerializer.Serialize(spec.Clone()))!;
        Assert.True(back.Indicators!.Volume);
        Assert.False(ChartSpec.Of("ES", "1m", "RTH").Indicators?.Volume ?? false);
        Assert.False(back.Indicators.Any);   // Any = podokna Delta/CVD; wolumen nie zajmuje podokna
    }
}
