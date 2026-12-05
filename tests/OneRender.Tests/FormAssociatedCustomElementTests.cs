using OneRender.Layout;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Form-associated custom elements (HTML §4.13.7): validity set through ElementInternals reaches :valid and :invalid, the page's validity API and the restyle.</summary>
public class FormAssociatedCustomElementTests
{
    private sealed class FaceDefinition(string name) : CustomElementDefinition(name)
    {
        public override bool FormAssociated => true;

        public override MutableNode Construct(MutableDocument document) => document.CustomElements.ConstructHtmlElement(this);
    }

    private const string Html =
        "<!DOCTYPE html><html><head><style>" +
        "html,body{margin:0}x-face{display:block;width:20px;height:20px;margin:0}" +
        "x-face:invalid{margin-left:40px}x-face:valid{margin-left:10px}" +
        "</style></head><body><form id=f><x-face id=a></x-face><x-face id=b></x-face></form></body></html>";

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    private static (MutableDocument Doc, InteractivePage Page, ElementInternals A) Make()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        md.CustomElements.Define(new FaceDefinition("x-face"));
        ElementInternals a = md.CustomElements.AttachInternals(Find(md, "a"));
        var page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        return (md, page, a);
    }

    private static double Left(InteractivePage p, MutableDocument md, string id) => p.GetBoundingClientRect(Find(md, id)).X;

    [Fact]
    public void ValidityChangeRestylesValidAndInvalidWithoutARebuild()
    {
        (MutableDocument md, InteractivePage p, ElementInternals a) = Make();
        Assert.Equal(10, Left(p, md, "a"));
        a.SetValidity(ValidationProblems.ValueMissing, "needed");
        Assert.Equal(40, Left(p, md, "a"));
        Assert.Equal(10, Left(p, md, "b"));
        a.SetValidity(ValidationProblems.None);
        Assert.Equal(10, Left(p, md, "a"));
        Assert.Equal(0, p.MutationRebuildCount);
    }

    [Fact]
    public void HostFeedAndValidityApiAgreeWithTheSelectors()
    {
        (MutableDocument md, InteractivePage p, ElementInternals a) = Make();
        Node na = p.NodeOf(Find(md, "a"));
        Assert.True(p.GetValidity(na).Valid);
        Assert.True(p.CheckValidity(p.NodeOf(Find(md, "f"))));
        a.SetValidity(ValidationProblems.CustomError, "no");
        Assert.False(p.GetValidity(p.NodeOf(Find(md, "a"))).Valid);
        Assert.False(p.CheckValidity(p.NodeOf(Find(md, "f"))));
        Assert.True(p.GetValidity(p.NodeOf(Find(md, "b"))).Valid);
        Assert.Equal(40, Left(p, md, "a"));
        Find(md, "a").SetAttribute("readonly", "");
        Assert.True(p.CheckValidity(p.NodeOf(Find(md, "f"))));
    }

    [Fact]
    public void IncrementalValidityEqualsARebuild()
    {
        // A page that saw several validity changes shows what a page built after them shows (a second page on the same document is not
        // allowed, so the rebuild is a second document taken to the same state).
        (MutableDocument md, InteractivePage p, ElementInternals a) = Make();
        Assert.Equal(10, Left(p, md, "a"));
        a.SetValidity(ValidationProblems.ValueMissing, "x");
        Assert.Equal(40, Left(p, md, "a"));
        a.SetValidity(ValidationProblems.None);
        Assert.Equal(10, Left(p, md, "a"));
        a.SetValidity(ValidationProblems.TypeMismatch, "y");

        (MutableDocument md2, InteractivePage fresh, ElementInternals a2) = Make();
        a2.SetValidity(ValidationProblems.TypeMismatch, "y");
        Assert.Equal(Left(fresh, md2, "a"), Left(p, md, "a"));
        Assert.Equal(Left(fresh, md2, "b"), Left(p, md, "b"));
        Assert.Equal(40, Left(p, md, "a"));
        Assert.Equal(0, p.MutationRebuildCount);
    }

    [Fact]
    public void UserInvalidNeedsInteractionAndTheHostFeedReachesIt()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}x-face{display:block;width:20px;height:20px;margin:0}x-face:user-invalid{margin-left:40px}x-face:user-valid{margin-left:10px}</style><x-face id=a></x-face>");
        md.CustomElements.Define(new FaceDefinition("x-face"));
        ElementInternals a = md.CustomElements.AttachInternals(Find(md, "a"));
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        a.SetValidity(ValidationProblems.ValueMissing, "x");
        Assert.Equal(0, Left(p, md, "a"));
        p.SetUserInteracted(p.NodeOf(Find(md, "a")), true);
        Assert.Equal(40, Left(p, md, "a"));
        a.SetValidity(ValidationProblems.None);
        Assert.Equal(10, Left(p, md, "a"));
    }

    [Fact]
    public void ProbeSelect()
    {
        const string html = "<!doctype html><body style='margin:0;font:14px sans-serif'><select style='position:absolute;left:10px;top:10px;width:200px;border:1px solid #888;background:#eee'><option>Reader</option></select>";
        var img = OneRender.Image.HtmlRender.ToImage(html, new OneRender.Image.HtmlRenderOptions { Width = 240, Height = 40 });
        var sb = new System.Text.StringBuilder();
        for (int y = 8; y < 36; y++)
        {
            for (int x = 150; x < 215; x++)
            {
                int o = ((y * img.Width) + x) * 4;
                sb.Append(img.Pixels[o] < 120 ? '#' : img.Pixels[o] < 200 ? '+' : img.Pixels[o] < 250 ? '.' : ' ');
            }

            sb.Append('\n');
        }

        Assert.Fail(sb.ToString());
    }
}
