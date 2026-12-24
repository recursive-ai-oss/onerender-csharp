using OneRender.Image;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>A rectangle fill has the pixels of the same rectangle filled as a path, whether it is written as whole pixels or anti-aliased.</summary>
public class RasterWholePixelFillTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(2f)]
    public void RectanglesMatchTheSamePaths(float ratio)
    {
        for (int seed = 0; seed < 150; seed++)
        {
            DisplayList rects = Build(seed, asPaths: false), paths = Build(seed, asPaths: true);
            var options = new RasterOptions { DevicePixelRatio = ratio };
            RgbaImage expected = DisplayListRasterizer.Render(paths, 160, 120, options);
            Assert.Equal(expected.Pixels, DisplayListRasterizer.Render(rects, 160, 120, options).Pixels);

            var window = new RgbaImage(70, 50, new byte[70 * 50 * 4]);
            var same = new RgbaImage(70, 50, new byte[70 * 50 * 4]);
            DisplayListRasterizer.RenderWindow(paths, same, seed % 40, seed % 30, options: options);
            DisplayListRasterizer.RenderWindow(rects, window, seed % 40, seed % 30, options: options);
            Assert.Equal(same.Pixels, window.Pixels);
        }
    }

    private static DisplayList Build(int seed, bool asPaths)
    {
        var random = new Random(seed);
        var list = new DisplayList();
        var path = new PathBuffer();
        ulong next = 1;

        // Mostly whole and half numbers, so that edges land on pixel edges often and beside them often.
        float Number(int low, int high) => random.Next(low, high) + (random.Next(4) == 0 ? random.Next(1, 8) / 8f : 0f);
        RectF Area() => new(Number(-20, 140), Number(-20, 100), Number(1, 120), Number(1, 90));
        PaintColor Color() => new(random.Next(256) / 255f, random.Next(256) / 255f, random.Next(256) / 255f, random.Next(4) == 0 ? 0.5f : 1f);
        void Scope(int depth)
        {
            for (int i = random.Next(2, 6); i > 0; i--)
            {
                var id = new ItemId(next++);
                switch (depth < 3 ? random.Next(9) : 8)
                {
                    case 0:
                        list.PushClipRect(id, Area());
                        Scope(depth + 1);
                        list.PopClip();
                        break;
                    case 1:
                        list.PushClipRoundedRect(id, Area(), new CornerRadii(9, 9, 9, 9, 9, 9, 9, 9));
                        Scope(depth + 1);
                        list.PopClip();
                        break;
                    case 2:
                        list.PushTransform(id, System.Numerics.Matrix3x2.CreateScale(random.Next(2) == 0 ? -1 : 1.5f, 1) * System.Numerics.Matrix3x2.CreateTranslation(Number(0, 100), Number(-10, 30)));
                        Scope(depth + 1);
                        list.PopTransform();
                        break;
                    case 3:
                        list.PushGroup(id, 0.5f);
                        Scope(depth + 1);
                        list.PopGroup();
                        break;
                    default:
                        RectF r = Area();
                        PaintColor color = Color();
                        if (asPaths)
                        {
                            path.Clear();
                            path.MoveTo(r.X, r.Y);
                            path.LineTo(r.Right, r.Y);
                            path.LineTo(r.Right, r.Bottom);
                            path.LineTo(r.X, r.Bottom);
                            path.Close();
                            list.FillPath(id, path, color);
                        }
                        else
                        {
                            list.FillRect(id, r, color);
                        }

                        break;
                }
            }
        }

        Scope(0);
        return list;
    }
}
