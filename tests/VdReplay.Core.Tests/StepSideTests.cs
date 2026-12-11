using System.Text.Json;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

public class StepSideTests
{
    [Fact]
    public void Right_Grows_Right_And_Left_Grows_Left_From_The_Same_Line()
    {
        var r = StepSideGeometry.Place(StepSide.Right, 300, 700, 40);
        var l = StepSideGeometry.Place(StepSide.Left, 300, 700, 40);
        Assert.Equal(300, r.BaseX); Assert.Equal(300, l.BaseX);   // wspólna pionowa linia początku okresu
        Assert.Equal(1, r.Dir); Assert.Equal(-1, l.Dir);
        Assert.Equal(160, r.MaxW, 6); Assert.Equal(r.MaxW, l.MaxW, 6);   // 40% szerokości okresu (400 px)
    }

    [Fact]
    public void Left_Profile_Is_Hidden_When_The_Start_Line_Is_Off_The_Left_Edge_Right_One_Is_Not()
    {
        Assert.False(StepSideGeometry.Visible(StepSide.Left, -50, 350, 40, 1000));
        Assert.True(StepSideGeometry.Visible(StepSide.Right, -50, 350, 40, 1000));
        Assert.True(StepSideGeometry.Visible(StepSide.Left, 5, 405, 40, 1000));
        Assert.False(StepSideGeometry.Visible(StepSide.Left, 1200, 1600, 40, 1000));   // linia za prawą krawędzią, histogram 1040..1200 też
        Assert.True(StepSideGeometry.Visible(StepSide.Left, 1100, 1600, 40, 1000));    // cofa się do 900
        Assert.False(StepSideGeometry.Visible(StepSide.Right, 5, 15, 40, 1000));       // okres węższy niż 16 px
    }

    [Fact]
    public void Old_Settings_Without_Side_Load_As_Right_And_Side_Round_Trips()
    {
        var v = JsonSerializer.Deserialize<VaSettings>("""{"Steps":[{"Enabled":true,"Field":2},{"Enabled":true,"Side":1}]}""")!;
        v.Normalize();
        Assert.Equal(StepSide.Right, v.Steps[0].Side);
        Assert.Equal(StepSide.Left, v.Steps[1].Side);
        var back = JsonSerializer.Deserialize<VaSettings>(JsonSerializer.Serialize(v.Clone()))!; back.Normalize();
        Assert.Equal(StepSide.Left, back.Steps[1].Side);
        var broken = JsonSerializer.Deserialize<VaSettings>("""{"Steps":[{"Side":9}]}""")!; broken.Normalize();
        Assert.Equal(StepSide.Right, broken.Steps[0].Side);
    }

    [Fact]
    public void Letter_Marks_The_Side_In_The_Instance_Header() { Assert.Equal("L", StepSideGeometry.Letter(StepSide.Left)); Assert.Equal("R", StepSideGeometry.Letter(StepSide.Right)); }
}
