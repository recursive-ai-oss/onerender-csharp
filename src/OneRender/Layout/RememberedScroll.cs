using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// The remembered scroll offsets of anchor-positioned boxes (CSS Anchor Positioning 1 §3.3): for each anchor a box refers to, how far
/// scrolling and sticky positioning had carried it at the box's last anchor recalculation point. A page keeps this from layout to layout.
/// What a layout used becomes remembered when a frame is shown, for as long as the box stays generated and keeps the position option it
/// was laid out with.
/// </summary>
internal sealed class RememberedScroll
{
    private const int MaxBoxes = 4096;
    private const int MaxAnchors = 32;

    internal struct Offset
    {
        public int Node;
        public int Generation;
        public double X;
        public double Y;
    }

    internal sealed class Entry
    {
        private Offset[] _shown = new Offset[1];
        private Offset[] _used = new Offset[1];
        private int _shownCount, _usedCount;
        private int _shownOption, _usedOption;
        private bool _isShown, _recalculate;

        /// <summary>A layout of the box starts, with the position option it tries (-1 for its own styles).</summary>
        /// <param name="option">The option.</param>
        /// <param name="recalculate">Whether this layout is an anchor recalculation point, which takes the current offsets.</param>
        public void Begin(int option, bool recalculate)
        {
            _recalculate = recalculate;
            _usedOption = option;
            _usedCount = 0;
        }

        /// <summary>
        /// The offset this layout measures an anchor with: the remembered one while the box keeps the option it was remembered with, else
        /// where scrolling shows the anchor now (<paramref name="x"/>, <paramref name="y"/> on entry).
        /// </summary>
        public void Use(int node, int generation, ref double x, ref double y)
        {
            for (int i = 0; _isShown && !_recalculate && _shownOption == _usedOption && i < _shownCount; i++)
            {
                if (_shown[i].Node == node && _shown[i].Generation == generation)
                {
                    (x, y) = (_shown[i].X, _shown[i].Y);
                    break;
                }
            }

            for (int i = 0; i < _usedCount; i++)
            {
                if (_used[i].Node == node && _used[i].Generation == generation)
                {
                    return;
                }
            }

            if (_usedCount == MaxAnchors)
            {
                return;
            }

            if (_usedCount == _used.Length)
            {
                Array.Resize(ref _used, _used.Length * 2);
            }

            _used[_usedCount++] = new Offset { Node = node, Generation = generation, X = x, Y = y };
        }

        public void Show()
        {
            if (_shown.Length < _usedCount)
            {
                _shown = new Offset[_used.Length];
            }

            Array.Copy(_used, _shown, _usedCount);
            _shownCount = _usedCount;
            _shownOption = _usedOption;
            _isShown = true;
        }
    }

    private readonly Dictionary<(int Node, int Generation), Entry> _entries = new();
    private readonly List<(int Node, int Generation)> _gone = new();

    /// <summary>The record of a box, made when there is none; null when the page already keeps as many as it may.</summary>
    public Entry? Of(int node, int generation)
    {
        if (!_entries.TryGetValue((node, generation), out Entry? e) && _entries.Count < MaxBoxes)
        {
            _entries.Add((node, generation), e = new Entry());
        }

        return e;
    }

    /// <summary>A frame is shown: what each box used is remembered. A box that is no longer generated forgets.</summary>
    public void Record(BoxTree boxes)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<(int Node, int Generation), Entry> pair in _entries)
        {
            (int node, int generation) = pair.Key;
            if (boxes.Styled.GenerationOf(node) != generation || boxes.PrincipalBox(boxes.Styled.Make(node)).IsNull)
            {
                _gone.Add(pair.Key);
            }
            else
            {
                pair.Value.Show();
            }
        }

        foreach ((int Node, int Generation) key in _gone)
        {
            _entries.Remove(key);
        }

        _gone.Clear();
    }
}
