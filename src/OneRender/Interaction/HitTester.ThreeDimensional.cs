using System.Numerics;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// 3D rendering contexts and perspective (CSS Transforms 2 sections 4 and 5) for hit testing: the same matrices and the same order of planes
// as the painter's.
public sealed partial class HitTester : IBoxMatrixSource
{
    private int[] _planeRoot = new int[64];
    private int[] _planeDepth = new int[64];
    private bool _has3D;
    private PlaneOrder? _planeOrder;
    private Comparison<int>? _comparePlanes;

    FragmentTree IBoxMatrixSource.Fragments => _tree;

    BoxTree IBoxMatrixSource.Boxes => _boxes;

    bool IBoxMatrixSource.OwnMatrix(int fragment, out Matrix4x4 m)
    {
        m = Matrix4x4.Identity;
        Box box = _boxes.Make(_tree.BoxOf(fragment));
        return box.IsTransformable && box.Values.HasTransform && ComputeOwnTransform(fragment, out m);
    }

    bool IBoxMatrixSource.ChildPerspective(int fragment, out Matrix4x4 m)
    {
        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(fragment)).Values;
        Rect bb = _tree.BorderBoxOf(fragment);
        double x = _absX[fragment], y = _absY[fragment];
        if (_scroll is not null && v.IsScrollContainer)
        {
            ScrollOffset(fragment, out double sx, out double sy);
            x += sx;
            y += sy;
        }

        return TransformGeometry.Perspective(in v, new RectF((float)x, (float)y, (float)bb.Width, (float)bb.Height), out m);
    }

    // Whether anything but the element's own transform properties can move it: a perspective or a 3D rendering context above it.
    private bool MovedByParent(int fragment)
    {
        int p = ThreeDimensional.ParentOf(this, fragment);
        if (p < 0)
        {
            return false;
        }

        ref readonly ComputedValues pv = ref _boxes.Make(_tree.BoxOf(p)).Values;
        return pv.Perspective > 0 || pv.TransformStyle == TransformStyleKind.Preserve3D;
    }

    // The matrix from the fragment's space to the space of its containing plane, flattened. Hit testing undoes the chain of ancestors one
    // at a time, so a participant of a 3D rendering context gets its accumulated matrix with its parent's taken off.
    private bool ComputeTransform(int a, out Matrix4x4 m)
    {
        m = Matrix4x4.Identity;
        Box box = _boxes.Make(_tree.BoxOf(a));
        if (!box.IsTransformable)
        {
            return false;
        }

        int p = ThreeDimensional.ParentOf(this, a);
        if (ThreeDimensional.Participates(this, a))
        {
            bool own = ThreeDimensional.Accumulated(this, a, out Matrix4x4 mine);
            bool above = ThreeDimensional.Accumulated(this, p, out Matrix4x4 parents);
            if (!own && !above)
            {
                return false;
            }

            m = ThreeDimensional.RelativeToParent(in mine, in parents);
            return true;
        }

        bool has = box.Values.HasTransform && ComputeOwnTransform(a, out m);
        if (p >= 0 && ((IBoxMatrixSource)this).ChildPerspective(p, out Matrix4x4 perspective))
        {
            m = has ? m * perspective : perspective;
            has = true;
        }

        if (has)
        {
            m = ThreeDimensional.Flatten(in m);
        }

        return has;
    }

    // Transforms 2 section 4.1.5: an element whose back faces the viewer is not there to be hit. One that extends a 3D rendering context
    // still has participants that are.
    private bool HiddenBack(int a)
    {
        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(a)).Values;
        if (!v.BackfaceHidden || v.UsesPreserve3D)
        {
            return false;
        }

        bool has = ThreeDimensional.Participates(this, a) ? ThreeDimensional.Accumulated(this, a, out Matrix4x4 m) : ((IBoxMatrixSource)this).OwnMatrix(a, out m);
        return has && ThreeDimensional.FacesAway(in m);
    }

    // As the painter's: a participant paints beside the establishing element, at its z-order step, ordered by depth.
    private int JoinContext(int f, int z)
    {
        int root = ThreeDimensional.Root(this, f);
        if (root <= 0 || _planeRootZ(root) is not int rootZ)
        {
            return z;
        }

        if (_planeRoot[root] == 0)
        {
            _planeRoot[root] = root;
            _planeDepth[root] = DepthOfPlane(root);
        }

        _planeRoot[f] = root;
        _planeDepth[f] = DepthOfPlane(f);
        return rootZ;
    }

    private int? _planeRootZ(int root)
    {
        for (int k = _sortCount - 1; k >= 0; k--)
        {
            if (_sortFrags[k] == root)
            {
                return (int)((_sortKeys[k] >> 32) - 0x80000000L);
            }
        }

        return null;
    }

    private int DepthOfPlane(int f)
    {
        if (!ThreeDimensional.Accumulated(this, f, out Matrix4x4 m))
        {
            return 0;
        }

        Rect bb = _tree.BorderBoxOf(f);
        return ThreeDimensional.Depth(in m, _absX[f] + (bb.Width / 2), _absY[f] + (bb.Height / 2));
    }

    private void SortPlanes()
    {
        for (int start = 0, end = 1; end <= _sortCount; end++)
        {
            if (end == _sortCount || _sortKeys[end] != _sortKeys[start])
            {
                if (end - start > 1)
                {
                    _planeOrder ??= new PlaneOrder();
                    _planeOrder.Depth = _planeDepth;
                    _comparePlanes ??= _planeOrder.Compare;
                    _sortFrags.AsSpan(start, end - start).Sort(_comparePlanes);
                }

                start = end;
            }
        }
    }
}
