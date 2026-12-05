namespace OneRender.Interaction;

// The legacy keyCode values browsers report (UI Events, "Legacy key models" and the keyCode tables of its legacy appendix). Letters and
// digits are layout-independent: the code follows the physical key when the host names it, else the character.
internal static class LegacyKeys
{
    /// <summary>The <c>keyCode</c> of a <c>keydown</c> or <c>keyup</c>; 0 when the key has no legacy code.</summary>
    internal static int KeyCode(string key, string? code)
    {
        if (!string.IsNullOrEmpty(code))
        {
            int fromCode = FromCode(code);
            if (fromCode != 0)
            {
                return fromCode;
            }
        }

        if (key.Length == 1)
        {
            char c = key[0];
            if (c is >= 'a' and <= 'z')
            {
                return c - 'a' + 65;
            }

            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                return c;
            }

            return c switch
            {
                ' ' => 32,
                ';' or ':' => 186,
                '=' or '+' => 187,
                ',' or '<' => 188,
                '-' or '_' => 189,
                '.' or '>' => 190,
                '/' or '?' => 191,
                '`' or '~' => 192,
                '[' or '{' => 219,
                '\\' or '|' => 220,
                ']' or '}' => 221,
                '\'' or '"' => 222,
                _ => 0,
            };
        }

        return key switch
        {
            "Backspace" => 8,
            "Tab" => 9,
            "Enter" => 13,
            "Shift" => 16,
            "Control" => 17,
            "Alt" => 18,
            "Pause" => 19,
            "CapsLock" => 20,
            "Escape" => 27,
            "PageUp" => 33,
            "PageDown" => 34,
            "End" => 35,
            "Home" => 36,
            "ArrowLeft" => 37,
            "ArrowUp" => 38,
            "ArrowRight" => 39,
            "ArrowDown" => 40,
            "Insert" => 45,
            "Delete" => 46,
            "Meta" => 91,
            "ContextMenu" => 93,
            "NumLock" => 144,
            "ScrollLock" => 145,
            _ => FunctionKey(key),
        };
    }

    private static int FunctionKey(string key)
    {
        if (key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 12)
        {
            return 111 + n;
        }

        return 0;
    }

    private static int FromCode(string code)
    {
        if (code.Length == 4 && code.StartsWith("Key", StringComparison.Ordinal) && code[3] is >= 'A' and <= 'Z')
        {
            return code[3];
        }

        if (code.Length == 6 && code.StartsWith("Digit", StringComparison.Ordinal) && code[5] is >= '0' and <= '9')
        {
            return code[5];
        }

        return code switch
        {
            "Semicolon" => 186,
            "Equal" => 187,
            "Comma" => 188,
            "Minus" => 189,
            "Period" => 190,
            "Slash" => 191,
            "Backquote" => 192,
            "BracketLeft" => 219,
            "Backslash" => 220,
            "BracketRight" => 221,
            "Quote" => 222,
            "Space" => 32,
            _ => 0,
        };
    }
}
