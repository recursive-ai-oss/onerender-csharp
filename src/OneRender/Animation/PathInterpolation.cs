using System.Globalization;
using System.Text;
using OneRender.Style;

namespace OneRender.Animation;

/// <summary>
/// Interpolation of two SVG path strings as CSS does it (CSS Shapes 2 and Motion Path 1, "path() interpolation"): every command is made
/// absolute but keeps its letter, two paths interpolate when their letters agree one by one, and each argument interpolates on its own.
/// The strings are ones the path parser accepted.
/// </summary>
internal static class PathInterpolation
{
    private readonly record struct Command(char Letter, double[] Arguments);

    /// <summary>True when both paths have the same commands in the same order.</summary>
    public static bool Matches(string a, string b)
    {
        List<Command> x = Absolute(a), y = Absolute(b);
        if (x.Count != y.Count)
        {
            return false;
        }

        for (int i = 0; i < x.Count; i++)
        {
            if (x[i].Letter != y[i].Letter)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The path at progress <paramref name="t"/> between two paths that <see cref="Matches"/> accepted.</summary>
    public static string Mix(string a, string b, double t)
    {
        List<Command> x = Absolute(a), y = Absolute(b);
        var sb = new StringBuilder();
        for (int i = 0; i < x.Count && i < y.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(x[i].Letter);
            double[] from = x[i].Arguments, to = y[i].Arguments;
            for (int k = 0; k < from.Length; k++)
            {
                double value = from[k] + ((to[k] - from[k]) * t);
                if (x[i].Letter == 'A' && k is 3 or 4)
                {
                    value = value > 0 ? 1 : 0; // the arc flags are zero or one
                }

                sb.Append(' ').Append(CssText.Number(double.IsFinite(value) ? value : 0));
            }
        }

        return sb.ToString();
    }

    private static int ArgumentCount(char upper) => upper switch
    {
        'M' or 'L' or 'T' => 2,
        'H' or 'V' => 1,
        'C' => 6,
        'S' or 'Q' => 4,
        'A' => 7,
        _ => 0,
    };

    private static List<Command> Absolute(string data)
    {
        var commands = new List<Command>();
        int i = 0;
        char letter = '\0';
        double x = 0, y = 0, startX = 0, startY = 0;
        while (true)
        {
            SkipSeparators(data, ref i);
            if (i >= data.Length)
            {
                return commands;
            }

            if (char.IsAsciiLetter(data[i]))
            {
                letter = data[i++];
            }
            else if (letter is 'M' or 'm')
            {
                letter = letter == 'M' ? 'L' : 'l'; // further pairs after a moveto are linetos
            }

            char upper = char.ToUpperInvariant(letter);
            int n = ArgumentCount(upper);
            if (n == 0)
            {
                if (upper != 'Z')
                {
                    return commands;
                }

                commands.Add(new Command('Z', []));
                (x, y) = (startX, startY);
                letter = '\0';
                continue;
            }

            var args = new double[n];
            for (int k = 0; k < n; k++)
            {
                SkipSeparators(data, ref i);
                if (!(upper == 'A' && k is 3 or 4 ? TryFlag(data, ref i, out args[k]) : TryNumber(data, ref i, out args[k])))
                {
                    return commands;
                }
            }

            if (char.IsAsciiLetterLower(letter))
            {
                switch (upper)
                {
                    case 'H':
                        args[0] += x;
                        break;
                    case 'V':
                        args[0] += y;
                        break;
                    case 'A':
                        args[5] += x;
                        args[6] += y;
                        break;
                    default:
                        for (int k = 0; k + 1 < n; k += 2)
                        {
                            args[k] += x;
                            args[k + 1] += y;
                        }

                        break;
                }
            }

            switch (upper)
            {
                case 'H':
                    x = args[0];
                    break;
                case 'V':
                    y = args[0];
                    break;
                default:
                    (x, y) = (args[n - 2], args[n - 1]);
                    break;
            }

            if (upper == 'M')
            {
                (startX, startY) = (x, y);
            }

            commands.Add(new Command(upper, args));
        }
    }

    private static void SkipSeparators(string data, ref int i)
    {
        while (i < data.Length && (data[i] == ',' || char.IsWhiteSpace(data[i])))
        {
            i++;
        }
    }

    private static bool TryFlag(string data, ref int i, out double value)
    {
        value = 0;
        if (i >= data.Length || data[i] is not ('0' or '1'))
        {
            return false;
        }

        value = data[i++] - '0';
        return true;
    }

    private static bool TryNumber(string data, ref int i, out double value)
    {
        int start = i;
        if (i < data.Length && data[i] is '+' or '-')
        {
            i++;
        }

        while (i < data.Length && char.IsAsciiDigit(data[i]))
        {
            i++;
        }

        if (i < data.Length && data[i] == '.')
        {
            i++;
            while (i < data.Length && char.IsAsciiDigit(data[i]))
            {
                i++;
            }
        }

        if (i + 1 < data.Length && data[i] is 'e' or 'E' && (char.IsAsciiDigit(data[i + 1]) || (data[i + 1] is '+' or '-' && i + 2 < data.Length && char.IsAsciiDigit(data[i + 2]))))
        {
            i += 2;
            while (i < data.Length && char.IsAsciiDigit(data[i]))
            {
                i++;
            }
        }

        return double.TryParse(data.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
