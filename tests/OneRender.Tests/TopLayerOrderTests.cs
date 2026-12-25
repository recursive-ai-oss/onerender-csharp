using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using Xunit;

namespace OneRender.Tests;

/// <summary>The top layer keeps the order states were set in on the document, also when several were set before one flush.</summary>
public class TopLayerOrderTests
{
    private const string Page = "<!DOCTYPE html><html><head><style>dialog{border:0;padding:0;margin:0;width:100px;height:100px;position:fixed;left:0;top:0}" +
        "</style></head><body><dialog id=a></dialog><dialog id=b></dialog></body></html>";

    [Fact]
    public void ModalDialogsStackInTheOrderTheyWereShown()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        MutableNode body = md.Root.LastChild.LastChild;
        MutableNode a = body.FirstChild, b = a.NextSibling;
        a.SetAttribute("open", "");
        b.SetAttribute("open", "");

        // Against tree order.
        md.SetFormState(b, FormStateKind.Modal, true);
        md.SetFormState(a, FormStateKind.Modal, true);
        p.Flush();
        Assert.Equal("a", Ix.IdOf(p.ElementFromPoint(50, 50)));

        // Closed and shown again before the page looks: it goes to the top.
        md.SetFormState(b, FormStateKind.Modal, null);
        md.SetFormState(b, FormStateKind.Modal, true);
        p.Flush();
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(50, 50)));

        md.SetFormState(b, FormStateKind.Modal, null);
        b.RemoveAttribute("open");
        p.Flush();
        Assert.Equal("a", Ix.IdOf(p.ElementFromPoint(50, 50)));
    }
}
