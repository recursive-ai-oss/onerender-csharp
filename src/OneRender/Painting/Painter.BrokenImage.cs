using OneRender.Style;

namespace OneRender.Painting;

// The broken-image icon and frame (HTML rendering section 15.4.1). The specification leaves the look to the user agent; the shapes and colors
// here were read off Chrome 156's 16 x 16 icon (a page with a blue sky, a green hill, a torn diagonal and a folded corner) and drawn as a few
// flat shapes, so the display list needs no bitmap from the host.
public sealed partial class Painter
{
    private const int BrokenPart = 47;

    // A broken image with both sizes given draws a 1 px frame (#c0c0c0) and the icon inside it once the box is 18 px each way; below that
    // it draws nothing. An open axis (kind 2) gets the icon alone.
    private void PaintBrokenImage(int f, in ComputedValues v, in RectF box)
    {
        if (v.BrokenImage == 1)
        {
            if (box.Width < 18 || box.Height < 18)
            {
                return;
            }

            var line = new PaintColor(192 / 255f, 192 / 255f, 192 / 255f, 1);
            _list.FillRect(Id2(f, BrokenPart, 0), new RectF(box.X, box.Y, box.Width, 1), line);
            _list.FillRect(Id2(f, BrokenPart, 1), new RectF(box.X, box.Bottom - 1, box.Width, 1), line);
            _list.FillRect(Id2(f, BrokenPart, 2), new RectF(box.X, box.Y + 1, 1, box.Height - 2), line);
            _list.FillRect(Id2(f, BrokenPart, 3), new RectF(box.Right - 1, box.Y + 1, 1, box.Height - 2), line);
            PaintBrokenIcon(f, box.X + 1, box.Y + 1);
            return;
        }

        bool clip = box.Width < 16 || box.Height < 16;
        if (clip && _scopes < MaxScopes)
        {
            _list.PushClipRect(Id2(f, BrokenPart, 4), box);
            _scopes++;
            PaintBrokenIcon(f, box.X, box.Y);
            _list.PopClip();
            _scopes--;
            return;
        }

        PaintBrokenIcon(f, box.X, box.Y);
    }

    private void PaintBrokenIcon(int f, float x, float y)
    {
        static PaintColor Gray(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1);
        _list.FillRect(Id2(f, BrokenPart, 10), new RectF(x, y, 16, 16), Gray(154, 154, 155));
        _list.FillRect(Id2(f, BrokenPart, 11), new RectF(x + 1, y + 1, 14, 14), Gray(198, 216, 244));
        PaintColor green = Gray(88, 174, 57), white = Gray(255, 255, 255);
        ReadOnlySpan<byte> v8 = [(byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close];
        ReadOnlySpan<float> hill = [x + 1, y + 15, x + 1, y + 13, x + 4, y + 11, x + 5, y + 10, x + 8, y + 10, x + 10, y + 11, x + 10, y + 13, x + 8, y + 15];
        _list.FillPath(Id2(f, BrokenPart, 12), v8, hill, green);
        _list.FillRect(Id2(f, BrokenPart, 13), new RectF(x + 5, y + 3, 1, 1), white);
        _list.FillRect(Id2(f, BrokenPart, 14), new RectF(x + 4, y + 4, 4, 1), white);
        _list.FillRect(Id2(f, BrokenPart, 15), new RectF(x + 3, y + 5, 5, 1), white);
        ReadOnlySpan<byte> v5 = [(byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close];
        ReadOnlySpan<float> tear = [x + 14, y + 8, x + 16, y + 8, x + 16, y + 10, x + 11, y + 16, x + 8, y + 16];
        _list.FillPath(Id2(f, BrokenPart, 16), v5, tear, white);
        ReadOnlySpan<byte> v3 = [(byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close];
        ReadOnlySpan<float> fold = [x + 11, y, x + 16, y, x + 16, y + 5];
        _list.FillPath(Id2(f, BrokenPart, 17), v3, fold, white);
    }
}
