using VdReplay.Core.Updates;

namespace VdReplay.Core.Tests;

public class UpdateCheckTests
{
    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.0.1", "1.0.1")]
    [InlineData("V2.0", "2.0.0")]
    [InlineData("v1.2.3-beta.1", "1.2.3")]
    [InlineData("1.2.3+abc", "1.2.3")]
    public void ParseTag_Reads_Versions(string tag, string expected) => Assert.Equal(Version.Parse(expected), UpdateCheck.ParseTag(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v1.x.3")]
    [InlineData("v1.2.3.4")]
    [InlineData("v-1.2.3")]
    public void ParseTag_Rejects_Garbage(string? tag) => Assert.Null(UpdateCheck.ParseTag(tag));

    [Theory]
    [InlineData("v1.0.2", "1.0.1", true)]
    [InlineData("v1.0.1", "1.0.1", false)]
    [InlineData("v1.0.0", "1.0.1", false)]
    [InlineData("v1.10.0", "1.9.0", true)]
    [InlineData("v2.0.0", "1.99.99", true)]
    [InlineData("junk", "1.0.1", false)]
    [InlineData("v1.0.2", "?", false)]
    public void IsNewer_Compares_Numerically(string tag, string current, bool expected) => Assert.Equal(expected, UpdateCheck.IsNewer(tag, current));

    [Fact]
    public void ParseRelease_Reads_Tag_And_Url()
    {
        var r = UpdateCheck.ParseRelease("""{"tag_name":"v1.1.0","html_url":"https://github.com/Padrew0rglqhub/vd-replay/releases/tag/v1.1.0","draft":false}""");
        Assert.Equal(("v1.1.0", "https://github.com/Padrew0rglqhub/vd-replay/releases/tag/v1.1.0"), r);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"message":"Not Found"}""")]
    [InlineData("""{"tag_name":"v1.1.0"}""")]
    [InlineData("""{"tag_name":"v1.1.0","html_url":"http://evil.example/x"}""")]
    [InlineData("""{"tag_name":"v1.1.0","html_url":"https://github.com/x/y","prerelease":true}""")]
    [InlineData("""{"tag_name":5,"html_url":"https://github.com/x/y"}""")]
    public void ParseRelease_Returns_Null_For_Bad_Input(string json) => Assert.Null(UpdateCheck.ParseRelease(json));
}
