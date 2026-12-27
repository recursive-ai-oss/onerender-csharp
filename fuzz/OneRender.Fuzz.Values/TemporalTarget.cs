using System;
using OneRender.Forms;

namespace OneRender.Fuzz;

/// <summary>
/// The date and time value parsers of the input type states on arbitrary text: the first byte picks the type, a form feed splits the rest into value,
/// min, max and step. Nothing may throw; a sanitized value sanitizes to itself (a time keeps its spelling) and converts to a number; comparisons
/// against min, max and step must finish.
/// </summary>
internal static class TemporalTarget
{
    public static void Run(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2 || data.Length > 4096)
        {
            return;
        }

        TemporalType type = (TemporalType)(1 + (data[0] % 5));
        string[] parts = Targets.Decode(data[1..]).Split('\f');
        string value = parts[0];
        string? min = parts.Length > 1 ? parts[1] : null;
        string? max = parts.Length > 2 ? parts[2] : null;
        string? step = parts.Length > 3 ? parts[3] : null;

        string clean = TemporalValues.Sanitize(type, value);
        if (clean.Length > 0)
        {
            if (!string.Equals(TemporalValues.Sanitize(type, clean), clean, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("sanitize is not idempotent");
            }

            if (!TemporalValues.TryToNumber(type, clean, out long n))
            {
                throw new InvalidOperationException("a sanitized value has no number");
            }

            TemporalValues.IsStepMismatch(type, n, min, null, step);
            TemporalValues.RangeFlags(type, n, min, max, out _, out _);
        }

        TemporalValues.StepOf(type, step);
        TemporalValues.StepBase(type, min, value);
    }
}
