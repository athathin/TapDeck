using System.Runtime.InteropServices;
using System.Windows.Input;

namespace TapDeck.Services;

/// <summary>
/// Key combinations like "Ctrl+Alt+Shift+M": written by the editor from the keys the user presses, and pressed on the PC as if
/// typed (global shortcuts of apps like Discord, OBS or games pick them up).
/// </summary>
internal static class KeyPress
{
    /// <summary>The combination as text ("Ctrl+Shift+F9"), or null when only modifiers are held so far.</summary>
    public static string? Format(ModifierKeys modifiers, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
                or Key.LWin or Key.RWin or Key.System or Key.None)
            return null;

        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Name(key));
        return string.Join("+", parts);
    }

    private static string Name(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        Key.Return => "Enter",
        Key.Escape => "Esc",
        Key.Next => "PageDown",
        Key.Prior => "PageUp",
        _ => key.ToString()
    };

    /// <summary>A combination as people write it: "Ctrl+OemPlus" → "Ctrl+=", "OemOpenBrackets" → "[" (for showing only).</summary>
    public static string Display(string text) =>
        string.Join("+", text.Split('+').Select(part => part switch
        {
            "OemOpenBrackets" or "Oem4" => "[",
            "OemCloseBrackets" or "Oem6" => "]",
            "OemPlus" => "=",
            "OemMinus" => "-",
            "Oem5" or "OemPipe" or "OemBackslash" => "\\",
            "Oem3" or "OemTilde" => "`",
            "OemComma" => ",",
            "OemPeriod" => ".",
            "Oem2" or "OemQuestion" => "/",
            "Oem1" or "OemSemicolon" => ";",
            "Oem7" or "OemQuotes" => "'",
            _ => part
        }));

    /// <summary>The virtual-key codes of a combination (modifiers first), or null when it isn't one.</summary>
    public static List<byte>? Parse(string text)
    {
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;

        var keys = new List<byte>();
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var last = i == parts.Length - 1;
            byte? vk = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => 0x11,
                "alt" => 0x12,
                "shift" => 0x10,
                "win" or "windows" => 0x5B,
                _ => null
            };

            if (vk is null)
            {
                if (!last) return null;
                var name = part.Length == 1 && char.IsAsciiDigit(part[0]) ? "D" + part : part switch
                {
                    "Enter" => "Return",
                    "Esc" => "Escape",
                    "PageDown" => "Next",
                    "PageUp" => "Prior",
                    _ => part
                };
                if (!Enum.TryParse<Key>(name, ignoreCase: true, out var key)) return null;
                var code = KeyInterop.VirtualKeyFromKey(key);
                if (code is <= 0 or > 255) return null;
                vk = (byte)code;
            }
            else if (last)
            {
                return null;   // only modifiers
            }

            keys.Add(vk.Value);
        }
        return keys;
    }

    /// <summary>Presses the combination. Null when done, else why not.</summary>
    public static string? Send(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "This control has no key combination yet. Set one in TapDeck on the PC.";
        if (Parse(text) is not { } keys) return $"\"{text}\" isn't a key combination TapDeck understands.";

        var inputs = new List<Input>();
        foreach (var vk in keys) inputs.Add(KeyInput(vk, up: false));
        for (var i = keys.Count - 1; i >= 0; i--) inputs.Add(KeyInput(keys[i], up: true));

        var sent = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
        return sent == inputs.Count ? null : "Windows didn't take the key presses (an app running as administrator is in front?).";
    }

    // extended keys (arrows, Insert/Delete, Home/End, Page Up/Down, right-hand modifiers, Win) need the flag to be told apart
    private static bool Extended(byte vk) => vk is >= 0x21 and <= 0x2E or 0x5B or 0x5C or 0x6F or 0x90;

    private static Input KeyInput(byte vk, bool up) => new()
    {
        Type = 1,
        Keyboard = new KeyboardInput
        {
            VirtualKey = vk,
            ScanCode = (ushort)MapVirtualKey(vk, 0),
            Flags = (up ? 0x2u : 0) | (Extended(vk) ? 0x1u : 0)
        }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public KeyboardInput Keyboard;
        // (the union in INPUT is as big as MOUSEINPUT: padding keeps the size right on 64-bit)
        private readonly long _pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
}
