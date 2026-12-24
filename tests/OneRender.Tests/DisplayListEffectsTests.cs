using System.Numerics;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;

namespace OneRender.Tests;

/// <summary>The effect item kinds of display list format 1.2: limits, nesting, in-place patching and damage.</summary>
public class DisplayListEffectsTests
{
    private static ItemId Id(uint n) => ItemId.Of(n);

    private static PaintColor Red => PaintColor.FromBytes(255, 0, 0);

    [Fact]
    public void FilterChainsAndBlursAreBounded()
    {
        DisplayList l = new();
        FilterOp[] tooMany = new FilterOp[DisplayList.MaxFilterOps + 1];
        Array.Fill(tooMany, new FilterOp(FilterOpKind.Invert, 1f));
        Assert.Throws<DisplayListLimitException>(() => l.PushFilter(Id(1), tooMany));
        Assert.Throws<DisplayListLimitException>(() => l.PushFilter(Id(1), ReadOnlySpan<FilterOp>.Empty));
        Assert.Throws<DisplayListLimitException>(() => l.PushFilter(Id(1), [new FilterOp(FilterOpKind.Blur, DisplayList.MaxBlur + 1)]));
        l.PushFilter(Id(2), tooMany.AsSpan(0, DisplayList.MaxFilterOps));
        l.PopFilter();
        l.Validate();
        Assert.Equal(2, l.RequiredMinor);
    }

    [Fact]
    public void MaskLayersAreBounded()
    {
        DisplayList l = new();
        l.PushMask(Id(1));
        for (uint i = 0; i < DisplayList.MaxMaskLayers; i++)
        {
            l.PushMaskLayer(Id(10 + i), MaskLayerMode.Alpha, MaskCompositeOp.Add);
            l.FillRect(Id(100 + i), new RectF(0, 0, 4, 4), Red);
            l.PopMaskLayer();
        }

        Assert.Throws<DisplayListLimitException>(() => l.PushMaskLayer(Id(999), MaskLayerMode.Alpha, MaskCompositeOp.Add));
        l.PopMask();
        l.Validate();
    }

    [Fact]
    public void OversizedSvgIsRefused()
    {
        DisplayList l = new();
        Assert.Throws<DisplayListLimitException>(() => l.SvgImage(Id(1), new RectF(0, 0, 10, 10), new string('x', DisplayList.MaxSvgChars + 1), Red));
    }

    [Fact]
    public void EffectScopesNestToTheDepthLimitAndCloseInOrder()
    {
        DisplayList l = new();
        FilterOp[] blur = [new FilterOp(FilterOpKind.Blur, 1f)];
        int opened = 0;
        for (uint i = 1; i <= DisplayListLimits.MaxNestingDepth; i++)
        {
            switch (i % 3)
            {
                case 0: l.PushFilter(Id(i), blur); break;
                case 1: l.PushTransform3D(Id(i), Matrix4x4.CreateRotationY(0.1f)); break;
                default: l.PushMask(Id(i)); break;
            }

            opened++;
        }

        Assert.Equal(DisplayListLimits.MaxNestingDepth, l.OpenDepth);
        Assert.Throws<DisplayListLimitException>(() => l.PushFilter(Id(9999), blur));
        Assert.Throws<DisplayListException>(l.PopFilter);
        for (int i = opened; i >= 1; i--)
        {
            switch (i % 3)
            {
                case 0: l.PopFilter(); break;
                case 1: l.PopTransform(); break;
                default: l.PopMask(); break;
            }
        }

        l.Validate();
    }

    [Fact]
    public void ADeepEffectStackRastersWithoutRecursionOrHugeLayers()
    {
        DisplayList l = new();
        DisplayList ok = Groups(30);
        RgbaImage img = DisplayListRasterizer.Render(ok, 32, 32);
        Assert.True(img.Pixels[((10 * 32) + 10) * 4] > 200);
        // Past the layers the rasterizer allows the content is drawn without them, and one diagnostic says so.
        var diagnostics = new DiagnosticBag();
        RgbaImage deep = DisplayListRasterizer.Render(Groups(100), 32, 32, new RasterOptions { Diagnostics = diagnostics });
        Assert.True(deep.Pixels[((10 * 32) + 10) * 4] > 200);
        Assert.Single(diagnostics.Items, d => d.Kind == DiagnosticKind.LimitExceeded);
    }

    [Fact]
    public void PatchingA3DTransformMovesTheDamageAndNothingElse()
    {
        DisplayList a = Build(Persp(10));
        DisplayList b = Build(Persp(30));
        DamageRegion d = new();
        DisplayList.ComputeDamage(a, b, d);
        Assert.False(d.IsEmpty);
        Assert.True(d.Bounds.X <= 10 && d.Bounds.Right >= 45);

        DamageRegion patched = new();
        a.PatchTransform3D(Id(1), Persp(30), patched);
        Assert.False(patched.IsEmpty);
        DamageRegion none = new();
        DisplayList.ComputeDamage(a, b, none);
        Assert.True(none.IsEmpty);
        Assert.ThrowsAny<ArgumentException>(() => a.PatchTransform3D(Id(1), new Matrix4x4(float.NaN, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)));
    }

    [Fact]
    public void AFilterOutsetWidensTheDamageOfItsContent()
    {
        DisplayList a = new();
        a.PushFilter(Id(1), [new FilterOp(FilterOpKind.Blur, 5f)]);
        a.FillRect(Id(2), new RectF(20, 20, 10, 10), Red);
        a.PopFilter();
        DisplayList b = new();
        b.PushFilter(Id(1), [new FilterOp(FilterOpKind.Blur, 5f)]);
        b.FillRect(Id(2), new RectF(20, 20, 10, 10), PaintColor.FromBytes(0, 0, 255));
        b.PopFilter();
        DamageRegion d = new();
        DisplayList.ComputeDamage(a, b, d);
        Assert.True(d.Bounds.X < 12 && d.Bounds.Right > 38, "blurred ink reaches 3 sigma past the box: " + d.Bounds);
    }

    [Fact]
    public void AUrlFilterStepCarriesItsMarkupAndRegionAndNeedsMinorFour()
    {
        DisplayList plain = new();
        plain.PushFilter(Id(1), [new FilterOp(FilterOpKind.Blur, 2f)]);
        plain.PopFilter();
        Assert.True(plain.RequiredMinor < 4);

        DisplayList l = new();
        var region = new RectF(-2, -3, 40, 50);
        l.PushFilter(
            Id(1),
            [new FilterOp(FilterOpKind.Blur, 1f), new FilterOp(FilterOpKind.Url, 0f)],
            [new FilterReference("<filter id='f'/>", region, 5f, 6f, 30f, 40f)]);
        l.FillRect(Id(2), new RectF(0, 0, 10, 10), Red);
        l.PopFilter();
        Assert.Equal(4, l.RequiredMinor);
        DisplayItem item = l[0];
        Assert.Equal(2, item.FilterOpCount);
        Assert.Null(item.GetFilterReference(0, out _, out _, out _, out _, out _));
        string? markup = item.GetFilterReference(1, out RectF r, out float ox, out float oy, out float bw, out float bh);
        Assert.Equal("<filter id='f'/>", markup);
        Assert.Equal(region, r);
        Assert.Equal((5f, 6f, 30f, 40f), (ox, oy, bw, bh));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DisplayList().PushFilter(Id(1), [new FilterOp(FilterOpKind.Url, 3f)], []));
    }

    [Fact]
    public void AFilterReferenceFromMarkupNamesTheFilterElementById()
    {
        InteractivePage p = Ix.Page(
            "<svg width='0' height='0'><filter id='blurry'><feGaussianBlur stdDeviation='2'/></filter></svg>"
            + "<div style='width:40px;height:40px;background:red;filter:url(#blurry) blur(1px)'></div>",
            100,
            100);
        var list = new DisplayList();
        p.Page.Paint(list);
        DisplayItem filter = default;
        bool found = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.PushFilter)
            {
                filter = list[i];
                found = true;
            }
        }

        Assert.True(found);
        Assert.Equal(2, filter.FilterOpCount);
        Assert.Equal("blurry", filter.GetFilterElementId(0));
        Assert.Null(filter.GetFilterElementId(1));
    }

    [Fact]
    public void ABackdropFilterRemembersHowManyLayerScopesItLooksThrough()
    {
        DisplayList l = new();
        l.BackdropFilter(Id(1), new RectF(0, 0, 10, 10), default, [new FilterOp(FilterOpKind.Blur, 3f)], 2);
        l.BackdropFilter(Id(2), new RectF(0, 0, 10, 10), default, [new FilterOp(FilterOpKind.Blur, 3f)]);
        Assert.Equal(2, l[0].BackdropThrough);
        Assert.Equal(0, l[1].BackdropThrough);
        Assert.Equal(1, l[0].FilterOpCount);
    }

    private static DisplayList Groups(int n)
    {
        DisplayList l = new();
        for (uint i = 1; i <= n; i++)
        {
            l.PushGroup(Id(i), 0.99f);
        }

        l.FillRect(Id(500), new RectF(0, 0, 20, 20), Red);
        for (int i = 0; i < n; i++)
        {
            l.PopGroup();
        }

        return l;
    }

    private static Matrix4x4 Persp(float tx)
    {
        Matrix4x4 m = Matrix4x4.CreateTranslation(tx, 0, 0);
        m.M14 = 0.001f;
        return m;
    }

    private static DisplayList Build(Matrix4x4 m)
    {
        DisplayList l = new();
        l.PushTransform3D(Id(1), m);
        l.FillRect(Id(2), new RectF(0, 0, 20, 20), Red);
        l.PopTransform();
        return l;
    }
}
