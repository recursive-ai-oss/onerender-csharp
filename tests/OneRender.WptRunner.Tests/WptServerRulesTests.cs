using OneRender.WptRunner.Chrome;

namespace OneRender.WptRunner.Tests;

public class WptServerRulesTests
{
    [Fact]
    public void OnlyFilesWithTheSubFlagAreSubstituted()
    {
        Assert.True(WptServerRules.IsSubstituted("css/a/x.sub.html"));
        Assert.True(WptServerRules.IsSubstituted("css/a/x.sub.https.html"));
        Assert.False(WptServerRules.IsSubstituted("css/sub.d/x.html"));
    }

    [Fact]
    public void HostPortAndAlternateHostVariablesAreReplaced()
    {
        string s = WptServerRules.Substitute(
            "http://{{hosts[][]}}:{{ports[http][1]}}/a http://{{hosts[alt][]}}:{{ports[http][0]}}/b {{domains[www]}} {{location[path]}} {{nothing}}",
            5000,
            "css/t.sub.html");
        Assert.Equal("http://127.0.0.1:5000/a http://localhost:5000/b www.localhost /css/t.sub.html {{nothing}}", s);
    }

    [Fact]
    public void PipesGiveHeadersAndStatus()
    {
        (List<(string Name, string Value)> headers, int status) = WptServerRules.ParsePipe("?pipe=header(Access-Control-Allow-Origin,*)|status(404)", 1);
        Assert.Equal(404, status);
        Assert.Equal([("Access-Control-Allow-Origin", "*")], headers);
        Assert.Equal(200, WptServerRules.ParsePipe(null, 1).Status);
    }

    [Fact]
    public void HeadersFileGivesOneHeaderPerLine()
    {
        List<(string Name, string Value)> h = WptServerRules.ParseHeadersFile("Content-Type: text/css;charset=iso-8859-1\n\nbad line\nLink: <a.css>; rel="stylesheet"\n");
        Assert.Equal([("Content-Type", "text/css;charset=iso-8859-1"), ("Link", "<a.css>; rel="stylesheet"")], h);
    }
}
