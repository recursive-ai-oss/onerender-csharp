using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A host need not paint every frame: what an earlier <see cref="InteractivePage.Advance"/> changed stays owed to the painted list until a
/// paint or a patch takes it (CSS Animations 1 §3: a filling animation keeps its last value after its frame).
/// </summary>
public class RepaintAfterAdvancesTests
{
    private const string Css =
        "<!DOCTYPE html><style>body{margin:0}div{width:50px;height:50px;background:#f0f}" +
        "@keyframes move{to{transform:translateX(500px)}}@keyframes leave{to{transform:translateY(5000px)}}@keyframes spin{to{transform:rotate(360deg)}}</style>";

    private const string Spinner = "<div style='margin-top:50px;animation:spin 1s linear infinite'></div>";

    private sealed class Host
    {
        public Host(string body)
        {
            Page = InteractivePage.Create(
                MutableDocument.Parse(Css + body),
                new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 },
                new InteractionOptions { AnimationStartTime = 0 });
        }

        public InteractivePage Page { get; }

        public Painter Painter { get; } = new();

        public RetainedDisplayList List { get; } = new();

        public PaintOptions Options { get; } = new(800, 600);

        public void Repaint() => Page.Repaint(Painter, List, Options);

        public void AssertAsFresh()
        {
            var fresh = new DisplayList();
            new Painter().Paint(Page.Page.Fragments, fresh, Options);
            Assert.Equal(Pixels(fresh), Pixels(List.Current));
        }

        public static byte[] Pixels(DisplayList list) =>
            DisplayListRasterizer.Render(list, 800, 600, new RasterOptions { Background = PaintColor.White }).Pixels;
    }

    /// <summary>A box reaches its end in the first of two frames between paints; another keeps moving.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABoxThatStoppedMovingIsPaintedWhereItStopped(bool patch)
    {
        var h = new Host("<div style='animation:move .5s linear forwards'></div>" + Spinner);
        h.Page.Advance(0);
        h.Page.Advance(250);
        h.Repaint();
        h.Page.Advance(600);
        h.Page.Advance(616);
        h.Page.Advance(633);
        if (patch)
        {
            Assert.True(h.Page.PatchAnimations(h.Painter, h.List) >= 0);
        }
        else
        {
            h.Repaint();
        }

        h.AssertAsFresh();
    }

    /// <summary>A box leaves the viewport between two paints and goes on moving out of sight: the place it left is damaged.</summary>
    [Fact]
    public void APlaceLeftBeforeABoxWentOutOfSightIsDamaged()
    {
        var h = new Host("<div style='animation:leave 1s steps(10,end) forwards'></div>" + Spinner);
        h.Page.Advance(0);
        h.Repaint();
        h.List.ClearDamage();
        h.Page.Advance(500);
        h.Page.Advance(700);
        h.Page.Advance(800);
        Assert.True(h.Page.PatchAnimations(h.Painter, h.List) >= 0);
        h.AssertAsFresh();
        Assert.Contains(Enumerable.Range(0, h.List.Damage.Count), i => h.List.Damage[i] is { X: <= 10, Y: <= 10 } r && r.Y + r.Height >= 40);
    }
}
