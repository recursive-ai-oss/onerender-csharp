using System.Numerics;

namespace OneRender;

/// <summary>
/// An array kept in blocks, so that no one allocation is large enough for the large object heap (85,000 bytes), whose own budget
/// starts full collections. The first block doubles up to the block size, so a short array costs little; after that whole blocks are
/// added and nothing is copied. A reference to an element stays good while the array grows past its first block.
/// </summary>
/// <remarks>
/// A mutable value: keep it in a field that is not read-only. <c>default</c> is not usable; the constructor sets the block size,
/// which must keep a block under 85,000 bytes.
/// </remarks>
internal struct PagedArray<T>
{
    private const int FirstElements = 8;

    private readonly int _shift;
    private T[][] _blocks;
    private int _capacity;

    public PagedArray(int shift, int length = 0)
    {
        _shift = shift;
        _blocks = [];
        _capacity = 0;
        Length = 0;
        Grow(length);
    }

    /// <summary>The length asked for so far; the blocks may hold a little more.</summary>
    public int Length { get; private set; }

    public readonly ref T this[int index] => ref _blocks[index >> _shift][index & ((1 << _shift) - 1)];

    /// <summary>Makes the array at least <paramref name="length"/> long. What it holds stays; new elements are default.</summary>
    public void Grow(int length)
    {
        if (length <= Length)
        {
            return;
        }

        Length = length;
        int block = 1 << _shift;
        if (_capacity < block && _capacity < length)
        {
            int first = length >= block ? block : Math.Min(block, (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(length, FirstElements)));
            if (_blocks.Length == 0)
            {
                _blocks = [new T[first]];
            }
            else
            {
                Array.Resize(ref _blocks[0], first);
            }

            _capacity = first;
        }

        while (_capacity < length)
        {
            int count = _capacity >> _shift;
            if (count == _blocks.Length)
            {
                Array.Resize(ref _blocks, count * 2);
            }

            _blocks[count] = new T[block];
            _capacity += block;
        }
    }

    /// <summary>Sets every element to default, keeping the blocks.</summary>
    public readonly void Clear()
    {
        foreach (T[]? block in _blocks)
        {
            if (block is not null)
            {
                Array.Clear(block);
            }
        }
    }

    /// <summary>Drops the blocks.</summary>
    public void Release()
    {
        _blocks = [];
        _capacity = 0;
        Length = 0;
    }

    /// <summary>Copies as <see cref="Array.Copy(Array, int, Array, int, int)"/> does, also within one array where the ranges overlap.</summary>
    public readonly void CopyTo(int from, in PagedArray<T> target, int to, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        int size = 1 << _shift, targetSize = 1 << target._shift;
        if (ReferenceEquals(_blocks, target._blocks) && to > from)
        {
            // Backwards, so that nothing is overwritten before it was read.
            int fromEnd = from + count, toEnd = to + count;
            while (count > 0)
            {
                int n = Math.Min(count, Math.Min(((fromEnd - 1) & (size - 1)) + 1, ((toEnd - 1) & (targetSize - 1)) + 1));
                fromEnd -= n;
                toEnd -= n;
                count -= n;
                Array.Copy(_blocks[fromEnd >> _shift], fromEnd & (size - 1), target._blocks[toEnd >> target._shift], toEnd & (targetSize - 1), n);
            }

            return;
        }

        while (count > 0)
        {
            int n = Math.Min(count, Math.Min(size - (from & (size - 1)), targetSize - (to & (targetSize - 1))));
            Array.Copy(_blocks[from >> _shift], from & (size - 1), target._blocks[to >> target._shift], to & (targetSize - 1), n);
            from += n;
            to += n;
            count -= n;
        }
    }
}
