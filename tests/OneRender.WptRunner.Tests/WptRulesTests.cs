using System.Linq;
using OneRender.Image;

namespace OneRender.WptRunner.Tests;

/// <summary>The rules that decide what WPT's own tooling counts as an automated reftest, and which documents need a script.</summary>
public sealed class WptRulesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wptrules-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void Write(string rel, string text)
    {
        string full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private sealed class Flat(ReftestStore store) : IReftestRenderer
    {
        public RgbaImage Render(string wptPath)
        {
            byte v = wptPath == ReftestParser.BlankDocument || !File.ReadAllText(store.FullPath(wptPath)).Contains("paint", StringComparison.Ordinal) ? (byte)255 : (byte)10;
            byte[] px = new byte[4 * 4 * 4];
            for (int i = 0; i < px.Length; i += 4)
            {
                px[i] = px[i + 1] = px[i + 2] = v;
                px[i + 3] = 255;
            }

            return new RgbaImage(4, 4, px);
        }
    }

    private Verdict Run(string test)
    {
        var store = new ReftestStore(_root);
        return new ReftestEvaluator(store, new Flat(store)).Run(test);
    }

    [Theory]
    [InlineData("a/foo-ref.html", true)]
    [InlineData("a/foo-notref.html", true)]
    [InlineData("a/ref-1.html", true)]
    [InlineData("a/foo_ref2_bar.xht", true)]
    [InlineData("a/reference/foo.html", true)]
    [InlineData("a/foo-reference.html", false)]
    [InlineData("a/prefix-001.html", false)]
    [InlineData("a/foo-manual.html", true)]
    [InlineData("a/foo-visual.html", true)]
    [InlineData("a/foo-print.html", false)]
    public void NamesThatWptDoesNotRunAsTests(string path, bool notATest)
    {
        Write(path, "<link rel=match href=x.html>");
        var store = new ReftestStore(_root);
        Assert.Equal(notATest, ReftestStore.NotAutomated(path, store.Get(path)!, includeFlagged: false) is not null);
    }

    [Theory]
    [InlineData("paged", true)]
    [InlineData("font", true)]
    [InlineData("interact animated", true)]
    [InlineData("ahem may", false)]
    [InlineData("", false)]
    public void CssManualFlagsMakeATestManual(string flags, bool manual)
    {
        Write("a/t.html", $"<meta name=flags content=\"{flags}\"><link rel=match href=r.html>");
        var store = new ReftestStore(_root);
        ReftestFile f = store.Get("a/t.html")!;
        Assert.Equal(manual, ReftestStore.NotAutomated("a/t.html", f, includeFlagged: false) is not null);
        Assert.Null(ReftestStore.NotAutomated("a/t.html", f, includeFlagged: true));
    }

    [Theory]
    [InlineData("<script>x()</script>", true)]
    [InlineData("<script type=\"text/javascript\">x()</script>", true)]
    [InlineData("<script type=module>x()</script>", true)]
    [InlineData("<script type=\"application/json\">{}</script>", false)]
    [InlineData("<script type=\"text/plain\">hi</script>", false)]
    [InlineData("<body onload=\"x()\">", true)]
    [InlineData("<p>write onload=x in text</p>", false)]
    public void ScriptDependence(string markup, bool script)
    {
        ReftestFile f = ReftestParser.Parse("a/t.html", "<link rel=match href=r.html>" + markup);
        Assert.Equal(script, f.HasScript);
    }

    [Fact]
    public void AboutBlankIsAWhitePageReference()
    {
        Write("a/blank.html", "<link rel=match href=\"about:blank\">");
        Write("a/paints.html", "<link rel=match href=\"about:blank\"> paint");
        Assert.Equal(Outcome.Blank, Run("a/blank.html").Outcome);
        Assert.Equal(Outcome.Fail, Run("a/paints.html").Outcome);
        Assert.Equal(ReftestParser.BlankDocument, ReftestParser.Resolve("a/t.html", "about:blank"));
    }

    [Fact]
    public void HrefWhitespaceIsStripped()
    {
        Assert.Equal("a/r.html", ReftestParser.Resolve("a/t.html", " r.html \n"));
        Write("a/t.html", "<link rel=match href=\"r.html \">paint");
        Write("a/r.html", "paint");
        Assert.Equal(Outcome.Pass, Run("a/t.html").Outcome);
    }

    [Fact]
    public void ModuleDirectoriesCanBeRecursiveOrTopOnlyAndBelongToASet()
    {
        Write("css/CSS2/top.html", "<link rel=match href=top-r.html>");
        Write("css/CSS2/sub/deep.html", "<link rel=match href=deep-r.html>");
        Write("css/CSS2/support/skip.html", "<link rel=match href=s.html>");
        Write("css/common/skip.html", "<link rel=match href=s.html>");
        string modules = Path.Combine(_root, "modules.json");
        File.WriteAllText(modules, """{"modules":[{"id":"a","set":"css","dirs":["css/CSS2/."]},{"id":"b","dirs":["css/CSS2"]},{"id":"c","dirs":["css/common"]}]}""");
        List<ModuleDef> m = ReftestStore.LoadModules(modules);
        Assert.Equal(["css", "core", "core"], m.Select(x => x.Set));
        var store = new ReftestStore(_root);
        Assert.Equal(["css/CSS2/top.html"], store.Discover(m[0]));
        Assert.Equal(["css/CSS2/sub/deep.html", "css/CSS2/top.html"], store.Discover(m[1]));
        Assert.Empty(store.Discover(m[2]));
    }
}
