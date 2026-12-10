using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A control's generated parts (the colour swatch and the like) survive the style tree being rebuilt for a new viewport, on a page built by DOM edits.</summary>
public class GeneratedControlPartsRelayoutTests
{
    private static (InteractivePage Page, MutableNode Control) Build(string control, bool parsed)
    {
        MutableDocument doc = MutableDocument.Parse(parsed
            ? "<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body><main>" + control + "<p id=log>text</p></main></body></html>"
            : "<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        if (!parsed)
        {
            // The way a component tree is built: the elements are made, given their attributes and inserted one by one.
            MutableDocument scratch = MutableDocument.Parse("<!DOCTYPE html><html><body>" + control + "</body></html>");
            MutableNode main = doc.CreateElement("main");
            for (MutableNode n = scratch.Root.QuerySelector("body").FirstChild; !n.IsNull; n = n.NextSibling)
            {
                main.AppendChild(Copy(doc, n));
            }

            MutableNode p = doc.CreateElement("p");
            p.SetAttribute("id", "log");
            p.AppendChild(doc.CreateTextNode("text"));
            main.AppendChild(p);
            doc.Root.QuerySelector("body").AppendChild(main);
            page.Flush();
        }

        return (page, doc.GetElementById("c"));
    }

    private static MutableNode Copy(MutableDocument doc, MutableNode n)
    {
        if (n.Kind == NodeKind.Text)
        {
            return doc.CreateTextNode(n.TextContent);
        }

        MutableNode e = doc.CreateElement(n.LocalName);
        foreach (var a in n.Attributes)
        {
            e.SetAttribute(a.LocalName, a.Value);
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            e.AppendChild(Copy(doc, c));
        }

        return e;
    }

    private static byte[] Raster(InteractivePage page)
    {
        var list = new DisplayList();
        page.Page.Paint(list);
        return DisplayListRasterizer.Render(list, 300, 200).Pixels.Clone() as byte[] ?? [];
    }

    [Theory]
    [InlineData("<input id=c type=file>")]
    [InlineData("<input id=c type=range value=30>")]
    [InlineData("<input id=c type=date value='2024-05-06'>")]
    [InlineData("<input id=c type=time value='10:20'>")]
    [InlineData("<input id=c type=datetime-local value='2024-05-06T10:20'>")]
    [InlineData("<input id=c type=month value='2024-05'>")]
    [InlineData("<input id=c type=week value='2024-W19'>")]
    [InlineData("<meter id=c value=0.4></meter>")]
    [InlineData("<progress id=c value=40 max=100></progress>")]
    [InlineData("<select id=c><option>One<option selected>Two</select>")]
    [InlineData("<select id=c multiple size=3><option>One<option selected>Two</select>")]
    [InlineData("<input id=c type=checkbox checked>")]
    [InlineData("<input id=c type=radio checked>")]
    [InlineData("<input id=c type=number value=5>")]
    [InlineData("<input id=c type=text value=hello placeholder=p>")]
    [InlineData("<textarea id=c>hello</textarea>")]
    [InlineData("<button id=c>Go</button>")]
    [InlineData("<details id=c open><summary>S</summary>body</details>")]
    [InlineData("<fieldset id=c><legend>L</legend>in</fieldset>")]
    [InlineData("<input id=c type=color value='#336699'>")]
    public void AControlLooksTheSameAfterTheViewportChangesAndComesBack(string control)
    {
        foreach (bool parsed in new[] { false, true })
        {
            var (page, _) = Build(control, parsed);
            byte[] first = Raster(page);
            page.SetViewport(200, 150, 1);
            page.Flush();
            page.SetViewport(300, 200, 1);
            page.Flush();
            byte[] again = Raster(page);
            Assert.True(first.AsSpan().SequenceEqual(again), (parsed ? "parsed: " : "edited: ") + control);
        }
    }

    private static (int R, int G, int B) Centre(InteractivePage page, MutableNode n)
    {
        var list = new DisplayList();
        page.Page.Paint(list);
        var img = DisplayListRasterizer.Render(list, 300, 200);
        Layout.Rect b = page.Layout.GetBoundingClientRect(page.NodeOf(n));
        int x = (int)(b.X + (b.Width / 2)), y = (int)(b.Y + (b.Height / 2));
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    [Theory]
    [InlineData(false, 200, 1.0)]
    [InlineData(false, 300, 2.0)]
    [InlineData(false, 300, 1.25)]
    [InlineData(true, 200, 1.0)]
    [InlineData(true, 300, 2.0)]
    public void TheColourSwatchSurvivesAViewportChange(bool parsed, double width, double ratio)
    {
        var (page, c) = Build("<input id=c type=color value='#336699'>", parsed);
        Assert.Equal((0x33, 0x66, 0x99), Centre(page, c));
        page.SetViewport(width, 200, ratio);
        page.Flush();
        Assert.Equal((0x33, 0x66, 0x99), Centre(page, c));
        page.SetViewport(300, 200, 1);
        page.Flush();
        Assert.Equal((0x33, 0x66, 0x99), Centre(page, c));
    }

    // Set US193_CAPTURE to a folder to get the PNGs the swatch test looks at: the page as built, then after a 2x zoom.
    [Fact]
    public void CapturesOfTheSwatchBeforeAndAfterAZoom()
    {
        string? dir = Environment.GetEnvironmentVariable("US193_CAPTURE");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        var (page, _) = Build("<input id=c type=color value='#336699'>", parsed: false);
        void Save(string name)
        {
            var list = new DisplayList();
            page.Page.Paint(list);
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), DisplayListRasterizer.Render(list, 300, 200).ToPng());
        }

        Save("1-built");
        page.SetViewport(150, 100, 2);
        page.Flush();
        Save("2-zoom-2x");
        page.SetViewport(300, 200, 1);
        page.Flush();
        Save("3-back");
    }
}
