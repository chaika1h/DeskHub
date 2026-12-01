namespace DeskHub.Core.Input;

/// <summary>
/// Serializable global keyboard shortcut using standard Win32 RegisterHotKey modifier
/// bitflags and Virtual-Key codes. Zero WPF/Win32 dependencies so it stays testable in Core.
/// </summary>
public sealed record HotkeyBinding(uint Modifiers, uint VirtualKey)
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint ModNoRepeat = 0x4000;

    public const uint VkA = 0x41;

    public static HotkeyBinding Empty { get; } = new(0, 0);
    public static HotkeyBinding DefaultAncCycle { get; } = new(ModControl | ModAlt, VkA);

    public bool IsEmpty => VirtualKey == 0;

    /// <summary>True when this binding has a non-modifier virtual key and at least one modifier (or is a function key F1-F24).</summary>
    public bool IsValid =>
        VirtualKey != 0 &&
        !IsModifierKey(VirtualKey) &&
        ((Modifiers & (ModAlt | ModControl | ModShift | ModWin)) != 0 || IsFunctionKey(VirtualKey));

    /// <summary>Modifiers bitmask ready for Win32 RegisterHotKey (includes MOD_NOREPEAT).</summary>
    public uint RegisterModifiers => (Modifiers & (ModAlt | ModControl | ModShift | ModWin)) | ModNoRepeat;

    /// <summary>Human-readable label such as "Ctrl + Alt + A", or empty string when unbound.</summary>
    public string DisplayText
    {
        get
        {
            if (IsEmpty)
            {
                return string.Empty;
            }

            var parts = new List<string>(4);
            if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((Modifiers & ModShift) != 0) parts.Add("Shift");
            if ((Modifiers & ModWin) != 0) parts.Add("Win");
            parts.Add(FormatVirtualKey(VirtualKey));
            return string.Join(" + ", parts);
        }
    }

    public static bool IsModifierKey(uint vk) => vk is
        0x10 or 0x11 or 0x12 or          // Shift, Ctrl, Alt
        0xA0 or 0xA1 or 0xA2 or 0xA3 or  // L/R Shift, L/R Ctrl
        0xA4 or 0xA5 or                  // L/R Alt
        0x5B or 0x5C;                    // L/R Win

    public static bool IsFunctionKey(uint vk) => vk is >= 0x70 and <= 0x87; // F1-F24

    public static string FormatVirtualKey(uint vk)
    {
        if (vk is >= 0x41 and <= 0x5A)
        {
            return ((char)vk).ToString();
        }
        if (vk is >= 0x30 and <= 0x39)
        {
            return ((char)vk).ToString();
        }
        if (vk is >= 0x70 and <= 0x87)
        {
            return $"F{vk - 0x6F}";
        }
        if (vk is >= 0x60 and <= 0x69)
        {
            return $"Num {vk - 0x60}";
        }

        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 => "Pause",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PgUp",
            0x22 => "PgDn",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Ins",
            0x2E => "Del",
            0x6A => "Num *",
            0x6B => "Num +",
            0x6D => "Num -",
            0x6E => "Num .",
            0x6F => "Num /",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => $"0x{vk:X2}",
        };
    }
}
