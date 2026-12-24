using System.Numerics;

namespace OneRender.Painting;

/// <summary>
/// Another matrix for one <see cref="ItemKind.PushTransform"/> item of a list, for a single drawing of it: the list itself stays as it is. A backend
/// that takes overrides draws the pixels the list would give after <see cref="DisplayList.PatchTransform"/> with the same id and matrix.
/// </summary>
/// <param name="Id">The id of the transform item.</param>
/// <param name="Matrix">The matrix to use in place of the item's own; every entry finite and within the list's coordinate range.</param>
public readonly record struct TransformOverride(ItemId Id, Matrix3x2 Matrix);

public sealed partial class DisplayList
{
    // The position of the closed transform item an override names, after the same checks PatchTransform makes.
    internal int FindOverride(in TransformOverride change)
    {
        CheckMatrix(change.Matrix);
        return FindClosed(change.Id, ItemKind.PushTransform);
    }

    // Item-local to root (or 3D plane) space inside the push at `push`; identity for no push.
    internal Matrix3x2 RootMatrixOf(int push) => push < 0 ? Matrix3x2.Identity : _states[_items[push].State].Ctm;

    internal int ParentPushOf(int index) => _items[index].Parent;
}
