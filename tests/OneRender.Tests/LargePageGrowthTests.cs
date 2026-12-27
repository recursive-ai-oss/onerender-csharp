using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A large page sizes its trees from its node counts before it fills them; more content than that must still fit.
public sealed class LargePageGrowthTests
{
    private const string Css = "<style>body{margin:0;font:16px Liberation Sans} .row::before{content:'a '} .row::after{content:' b'}</style>";

    private static string Rows(int count)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            sb.Append("<div class=row><span>item ").Append(i).Append("</span></div>");
        }

        return sb.ToString();
    }

    [Fact]
    public void APageThatOutgrowsItsFirstSizeLaysOutAsAFreshOne()
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };
        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html>" + Css + "<body>" + Rows(2000) + "</body>");
        using InteractivePage page = InteractivePage.Create(document, options);
        using (InteractivePage fresh = InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html>" + Css + "<body>" + Rows(2000) + "</body>"), options))
        {
            Assert.Equal(fresh.Page.Fragments.Dump(), page.Page.Fragments.Dump());
        }

        MutableNode body = document.Root.FirstChild;
        while (body.Kind != RecursiveAI.OneHtml.NodeKind.Element)
        {
            body = body.NextSibling;
        }

        body = body.LastChild;
        for (int i = 2000; i < 3000; i++)
        {
            MutableNode row = document.CreateElement("div");
            row.SetAttribute("class", "row");
            MutableNode span = document.CreateElement("span");
            span.AppendChild(document.CreateTextNode("item " + i));
            row.AppendChild(span);
            body.AppendChild(row);
        }

        page.Flush();
        using InteractivePage grown = InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html>" + Css + "<body>" + Rows(3000) + "</body>"), options);
        Assert.Equal(grown.Page.Fragments.Dump(), page.Page.Fragments.Dump());
    }
}
