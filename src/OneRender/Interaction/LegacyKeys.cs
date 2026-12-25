namespace OneRender.Interaction;

// The legacy keyCode values browsers report (UI Events, "Legacy key models" and the keyCode tables of its legacy appendix). A letter, digit
// or unshifted punctuation key has the value of the character the layout gives it; the physical key decides where the character does not.
internal static class LegacyKeys
{
    /// <summary>The <c>keyCode</c> of a <c>keydown</c> or <c>keyup</c>; 0 when the key has no legacy code.</summary>
    internal static int KeyCode(in KeyInput input)
    {
        string key = input.Key ?? string.Empty;
        string code = input.Code ?? string.Empty;

        // UI Events: a keydown the input method takes reports 229.
        if (input.Down && (input.IsComposing || key == "Process"))
        {
            return 229;
        }

        if (char.IsAsciiLetter(input.ShortcutLetter))
        {
            return input.ShortcutLetter & ~0x20;
        }

        char c = key.Length == 1 ? key[0] : '\0';
        if (char.IsAsciiLetter(c))
        {
            return c & ~0x20;
        }

        if (code.StartsWith("Numpad", StringComparison.Ordinal))
        {
            int numpad = FromNumpad(code, c);
            if (numpad != 0)
            {
                return numpad;
            }
        }
        else if (char.IsAsciiDigit(c))
        {
            return c;
        }

        // The digit keys keep their digit whatever they type (French unshifted, US shifted).
        bool digitKey = code.Length == 6 && code.StartsWith("Digit", StringComparison.Ordinal);
        if (!digitKey && (input.Modifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0 && Punctuation(c) is int mark and not 0)
        {
            return mark;
        }

        int fromCode = FromCode(code);
        if (fromCode != 0)
        {
            return fromCode;
        }

        if (key.Length == 1)
        {
            return c == ' ' ? 32 : Punctuation(c);
        }

        return key switch
        {
            "Backspace" => 8,
            "Tab" => 9,
            "Clear" => 12,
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
        if (key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 24)
        {
            return 111 + n;
        }

        return 0;
    }

    private static int Punctuation(char c) => c switch
    {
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

    // The number pad with Num Lock on; with it off the key is an arrow or a page key and is read as one.
    private static int FromNumpad(string code, char c) => code switch
    {
        "NumpadMultiply" => 106,
        "NumpadAdd" => 107,
        "NumpadSubtract" => 109,
        "NumpadDecimal" when c is '.' or ',' => 110,
        "NumpadDivide" => 111,
        _ => char.IsAsciiDigit(c) ? 96 + c - '0' : 0,
    };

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
