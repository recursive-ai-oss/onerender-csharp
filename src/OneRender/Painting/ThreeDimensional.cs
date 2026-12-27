using System.Numerics;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

/// <summary>The fragments and the matrices a 3D rendering context is computed from; the painter and hit testing both provide them.</summary>
internal interface IBoxMatrixSource
{
    /// <summary>The fragment tree.</summary>
    FragmentTree Fragments { get; }

    /// <summary>The box tree.</summary>
    BoxTree Boxes { get; }

    /// <summary>The matrix of the fragment's own transform properties, in root coordinates.</summary>
    bool OwnMatrix(int fragment, out Matrix4x4 m);

    /// <summary>The matrix of the perspective the fragment applies to its children, in root coordinates.</summary>
    bool ChildPerspective(int fragment, out Matrix4x4 m);
}

/// <summary>
/// CSS Transforms 2 §4: which elements share a 3D rendering context, the accumulated 3D transformation matrix of a participant, and what
/// is read from it (the flattened matrix it is drawn with, its depth and whether its back faces the viewer).
/// </summary>
internal static class ThreeDimensional
{
    // Deeper chains than any real document; stops the walk on hostile nesting.
    private const int MaxChain = 512;

    /// <summary>
    /// The fragment of the element's parent box, the one whose <c>perspective</c> and <c>transform-style</c> apply to it, or -1 when that
    /// parent has no box of its own around the fragment (an inline box split around a block, say).
    /// </summary>
    public static int ParentOf(IBoxMatrixSource source, int fragment)
    {
        FragmentTree tree = source.Fragments;
        BoxTree boxes = source.Boxes;
        if ((FragmentKind)tree.KindOf(fragment) != FragmentKind.Box)
        {
            return -1;
        }

        Box box = boxes.Make(tree.BoxOf(fragment));
        Box parent = box.Parent;
        while (!parent.IsNull && parent.IsAnonymous)
        {
            parent = parent.Parent;
        }

        if (parent.IsNull || !ChildOf(box, parent))
        {
            return -1;
        }

        for (int p = tree.ParentOf(fragment); p >= 0; p = tree.ParentOf(p))
        {
            if ((FragmentKind)tree.KindOf(p) == FragmentKind.Box && !boxes.Make(tree.BoxOf(p)).IsAnonymous)
            {
                return tree.BoxOf(p) == parent.Index ? p : -1;
            }
        }

        return -1;
    }

    // Block layout lifts a block out of an inline box it splits, so the box above is not always the element's parent element (or the one
    // above the display: contents elements in between).
    private static bool ChildOf(Box box, Box parent)
    {
        if (box.IsAnonymous)
        {
            return true;
        }

        StyledNode element = parent.Node;
        for (StyledNode n = box.Node.Parent; !n.IsNull; n = n.Parent)
        {
            if (n.Equals(element))
            {
                return true;
            }

            if (!n.Values.Display.IsContents)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>True when the element takes part in the 3D rendering context its parent establishes or extends.</summary>
    public static bool Participates(IBoxMatrixSource source, int fragment)
    {
        int p = ParentOf(source, fragment);
        return p >= 0 && Preserves(source, p);
    }

    /// <summary>The fragment that establishes the 3D rendering context the participant belongs to.</summary>
    public static int Root(IBoxMatrixSource source, int fragment)
    {
        int cur = fragment;
        for (int guard = 0; guard < MaxChain; guard++)
        {
            int p = ParentOf(source, cur);
            if (p < 0 || !Preserves(source, p))
            {
                break;
            }

            cur = p;
        }

        return cur;
    }

    private static bool Preserves(IBoxMatrixSource source, int fragment)
    {
        Box box = source.Boxes.Make(source.Fragments.BoxOf(fragment));
        return box.IsTransformable && box.Values.UsesPreserve3D;
    }

    /// <summary>
    /// The accumulated 3D transformation matrix (§4.1.3): the element's own transform, then its parent's perspective, then the same for
    /// each ancestor that is in the same context. False when all of them are absent.
    /// </summary>
    public static bool Accumulated(IBoxMatrixSource source, int fragment, out Matrix4x4 m)
    {
        m = Matrix4x4.Identity;
        bool any = false;
        int cur = fragment;
        for (int guard = 0; guard < MaxChain; guard++)
        {
            if (source.OwnMatrix(cur, out Matrix4x4 own))
            {
                m *= own;
                any = true;
            }

            int p = ParentOf(source, cur);
            if (p < 0)
            {
                break;
            }

            if (source.ChildPerspective(p, out Matrix4x4 perspective))
            {
                m *= perspective;
                any = true;
            }

            if (!Preserves(source, p))
            {
                break;
            }

            cur = p;
        }

        return any;
    }

    /// <summary>
    /// True when nothing above the participant moves it out of the plane its context was established in, so it can be painted beside
    /// the other planes without a matrix of its own and keep painting order among the coplanar ones (§4.1.2).
    /// </summary>
    public static bool Unmoved(IBoxMatrixSource source, int fragment) => !Accumulated(source, fragment, out Matrix4x4 m) || m.IsIdentity;

    /// <summary>The matrix that draws the z = 0 plane where the 3D matrix puts it: the z row and column are dropped.</summary>
    public static Matrix4x4 Flatten(in Matrix4x4 m) => new(
        m.M11, m.M12, 0, m.M14,
        m.M21, m.M22, 0, m.M24,
        0, 0, 1, 0,
        m.M41, m.M42, 0, m.M44);

    /// <summary>
    /// The z of the centre of the box after the matrix, in sixteenths of a pixel, so that planes meant to be coplanar compare equal
    /// despite rounding and keep their painting order.
    /// </summary>
    public static int Depth(in Matrix4x4 m, double x, double y)
    {
        double w = (x * m.M14) + (y * m.M24) + m.M44;
        double z = ((x * m.M13) + (y * m.M23) + m.M43) / (w > 1e-6 ? w : 1);
        return double.IsFinite(z) ? (int)Math.Clamp(Math.Round(z * 16), -1e9, 1e9) : 0;
    }

    /// <summary>
    /// §4.1.5: whether the back of the element's plane faces the viewer, from the z component of its transformed normal (the third
    /// diagonal entry of the inverse), which a mirroring within the plane leaves positive.
    /// </summary>
    public static bool FacesAway(in Matrix4x4 m) => Matrix4x4.Invert(m, out Matrix4x4 inverse) && inverse.M33 < -1e-6f;

    /// <summary>
    /// The matrix from the participant's space to its parent's flattened plane: its flattened accumulated matrix with the parent's taken
    /// off. Falls back to the flattened accumulated matrix when the parent's plane is seen edge-on and cannot be undone.
    /// </summary>
    public static Matrix4x4 RelativeToParent(in Matrix4x4 own, in Matrix4x4 parent) =>
        Matrix4x4.Invert(Flatten(in parent), out Matrix4x4 inverse) ? Flatten(Flatten(in own) * inverse) : Flatten(in own);
}

// Back to front; planes at one depth keep tree order, which fragment numbers follow.
internal sealed class PlaneOrder : IComparer<int>
{
    public int[] Depth = [];

    public int Compare(int x, int y) => Depth[x] != Depth[y] ? Depth[x].CompareTo(Depth[y]) : x.CompareTo(y);
}
