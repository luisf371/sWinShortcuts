using System.Windows.Input;
using sWinShortcuts.Models;

namespace sWinShortcuts.Utilities;

public static class KeyInteropUtilities
{
    private const ModifierKeys AllModifiers = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows;

    public static Key? NormalizeAppToggleKey(Key? key)
    {
        var vk = key.HasValue ? ToVirtualKey(key.Value) : 0;
        // App toggles cannot reserve modifiers: hooks still need their physical-state reconstruction.
        return vk is 0 or 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C
            ? null
            : key;
    }

    /// <summary>An app toggle shortcut: Ctrl/Alt/Shift/Win prefixes plus one non-modifier key, or None.</summary>
    public static KeyChord NormalizeAppToggle(KeyChord chord) =>
        chord.Input.Kind == InputTriggerKind.KeyboardKey && NormalizeAppToggleKey(chord.Input.Key) is { } key
            ? KeyChord.FromKey(key, chord.Modifiers & AllModifiers, chord.RightModifiers)
            : KeyChord.None;

    /// <summary>
    /// Packs an app toggle shortcut into one int, so the hook reads its key and prefixes together: bits 0-7 hold the
    /// virtual key, bits 8-11 the modifiers, and bits 12-15 the modifiers held on the right-hand key. 0 is unassigned.
    /// </summary>
    public static int ToAppToggleCode(KeyChord chord)
    {
        chord = NormalizeAppToggle(chord);
        return chord.IsEmpty ? 0 : ToVirtualKey(chord.Input.Key) | (int)chord.Modifiers << 8 | (int)chord.RightModifiers << 12;
    }

    public static int AppToggleVirtualKey(int code) => code & 0xFF;

    public static ModifierKeys AppToggleModifiers(int code) => (ModifierKeys)(code >> 8 & 0xF);

    public static ModifierKeys AppToggleRightModifiers(int code) => (ModifierKeys)(code >> 12 & 0xF);

    public static Key? FromVirtualKey(int virtualKey)
    {
        if (virtualKey <= 0)
        {
            return null;
        }

        try
        {
            var key = KeyInterop.KeyFromVirtualKey(virtualKey);
            // Treat an unmapped virtual key as "no key" (null), consistent with Deserialize("None") => null.
            return key == Key.None ? null : key;
        }
        catch
        {
            return null;
        }
    }

    public static ushort ToVirtualKey(Key key)
    {
        return (ushort)KeyInterop.VirtualKeyFromKey(key);
    }
}
