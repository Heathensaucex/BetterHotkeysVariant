// Key chords: parsing from the profile text and from the game's Input System binding paths.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityKey = UnityEngine.InputSystem.Key;

namespace BetterHotkeys;

/// <summary>The mouse buttons the game's Input System exposes. The numbering is the common mouse numbering:
/// Mouse 1 left, Mouse 2 right, Mouse 3 middle, Mouse 4 the first side button (back), Mouse 5 the second (forward).</summary>
public enum MouseKey { None = 0, Left, Right, Middle, Back, Forward }

/// <summary>A key a hotkey can bind: a keyboard key or a mouse button. Both are polled through the game's
/// Input System devices, so the game's own bindings and the mod's keys use the same controls.</summary>
public readonly struct InputKey : IEquatable<InputKey>
{
    public readonly Key KeyboardKey;
    public readonly MouseKey MouseButton;

    public InputKey(Key keyboardKey) { KeyboardKey = keyboardKey; MouseButton = MouseKey.None; }
    public InputKey(MouseKey mouseButton) { KeyboardKey = Key.None; MouseButton = mouseButton; }
    private InputKey(Key keyboardKey, MouseKey mouseButton) { KeyboardKey = keyboardKey; MouseButton = mouseButton; }

    public bool Valid => KeyboardKey != Key.None || MouseButton != MouseKey.None;
    public bool IsMouse => MouseButton != MouseKey.None;
    public bool IsKeyboard => KeyboardKey != Key.None;
    public bool IsModifier => IsKeyboard && (KeyboardKey is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt);

    public static implicit operator InputKey(Key key) => new(key);
    public static implicit operator InputKey(MouseKey mouse) => new(mouse);

    public bool Equals(InputKey other) => KeyboardKey == other.KeyboardKey && MouseButton == other.MouseButton;
    public override bool Equals(object obj) => obj is InputKey other && Equals(other);
    public override int GetHashCode() => IsMouse ? 0x10000 | (int)MouseButton : (int)KeyboardKey;
    public override string ToString() => IsMouse ? KeyNames.MouseName(MouseButton) : KeyboardKey.ToString();

    /// <summary>Currently held (polled, like the mod's other keys).</summary>
    public bool IsPressed
    {
        get
        {
            if (!Valid) return false;
            if (IsMouse) return WasMousePressed(MouseButton);
            try { return Keyboard.current?[KeyboardKey]?.isPressed == true; } catch { return false; }
        }
    }

    /// <summary>Went down this frame.</summary>
    public bool WasPressedThisFrame
    {
        get
        {
            if (!Valid) return false;
            if (IsMouse) return WasMousePressedThisFrame(MouseButton);
            try { return Keyboard.current?[KeyboardKey]?.wasPressedThisFrame == true; } catch { return false; }
        }
    }

    public static bool WasMousePressed(MouseKey button) => Control(button)?.isPressed == true;
    public static bool WasMousePressedThisFrame(MouseKey button) => Control(button)?.wasPressedThisFrame == true;

    private static ButtonControl Control(MouseKey button)
    {
        var m = Mouse.current;
        if (m == null) return null;
        return button switch
        {
            MouseKey.Left => m.leftButton,
            MouseKey.Right => m.rightButton,
            MouseKey.Middle => m.middleButton,
            MouseKey.Back => m.backButton,
            MouseKey.Forward => m.forwardButton,
            _ => null,
        };
    }
}

public readonly struct Chord : IEquatable<Chord>
{
    public readonly InputKey Key;
    public readonly bool Ctrl, Shift, Alt;
    public bool Valid => Key.Valid;

    public Chord(InputKey key, bool ctrl = false, bool shift = false, bool alt = false)
    { Key = key; Ctrl = ctrl; Shift = shift; Alt = alt; }

    public Chord WithoutAlt() => new(Key, Ctrl, Shift, false);
    public Chord WithoutShift() => new(Key, Ctrl, false, Alt);

    public bool Equals(Chord o) => Key.Equals(o.Key) && Ctrl == o.Ctrl && Shift == o.Shift && Alt == o.Alt;
    public override bool Equals(object obj) => obj is Chord c && Equals(c);
    public override int GetHashCode() => (Key.GetHashCode() << 3) | (Ctrl ? 1 : 0) | (Shift ? 2 : 0) | (Alt ? 4 : 0);

    /// <summary>The profile.json form: "Ctrl+Shift+Alt+KeyName" with Unity key names (stable across layouts).</summary>
    public string ToProfileString() =>
        !Valid ? "" : $"{(Ctrl ? "Ctrl+" : "")}{(Shift ? "Shift+" : "")}{(Alt ? "Alt+" : "")}{KeyNames.ProfileName(Key)}";

    /// <summary>"Ctrl+A": modifiers spelled out, the key as printed on your keyboard.</summary>
    public string ToLabel() =>
        !Valid ? "(none)" : $"{(Ctrl ? "Ctrl+" : "")}{(Shift ? "Shift+" : "")}{(Alt ? "Alt+" : "")}{KeyNames.Of(Key)}";

    public override string ToString() => ToLabel();

    /// <summary>The key as printed on your keyboard only (the HUD's key badges).</summary>
    public string ToShortString() =>
        !Valid ? "-" : $"{(Ctrl ? "C+" : "")}{(Shift ? "S+" : "")}{(Alt ? "A+" : "")}{KeyNames.Of(Key)}";

    /// <summary>
    /// "Ctrl+Shift+Alt+Key". Key is a Unity key name (physical US-layout position: Backquote, Q, Digit1,
    /// F10...), the character printed on your own keyboard (², &amp;, é, A...), or a mouse button name
    /// (Mouse1..Mouse5, MouseLeft, MouseBack...).
    /// </summary>
    public static Chord Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;
        bool ctrl = false, shift = false, alt = false;
        var key = default(InputKey);
        var trimmed = text.Trim();
        var trailingPlus = trimmed.EndsWith("+");
        var body = trailingPlus ? trimmed.Substring(0, trimmed.Length - 1) : trimmed;
        foreach (var raw in body.Split('+'))
        {
            var part = raw.Trim();
            if (part.Length == 0) continue;
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt": alt = true; break;
                default:
                    key = KeyNames.TryParseMouse(part, out var mouse) ? new InputKey(mouse) : new InputKey(ParseKey(part));
                    break;
            }
        }
        if (trailingPlus) key = new InputKey(ParseKey("+"));
        // A modifier alone ("Shift") is not a chord, and not worth a warning.
        if (!key.Valid && !(ctrl || shift || alt)) Plugin.L.LogWarning($"Unknown key in '{text}'.");
        return new Chord(key, ctrl, shift, alt);
    }

    private static bool TryParseKeyName(string s, out Key k)
    {
        k = UnityKey.None;
        if (string.IsNullOrEmpty(s) || char.IsDigit(s[0]) || s[0] == '-' || s[0] == '+') return false;
        return Enum.TryParse(s, true, out k) && k != UnityKey.None && k != UnityKey.IMESelected && Enum.IsDefined(typeof(UnityKey), k);
    }

    internal static Key ParseKey(string part)
    {
        if (string.IsNullOrEmpty(part)) return UnityKey.None;
        if (part.Length > 1 && TryParseKeyName(part, out var k)) return k;
        var named = KeyNames.Find(part);
        if (named != UnityKey.None) return named;
        try
        {
            var onLayout = Keyboard.current?.FindKeyOnCurrentKeyboardLayout(part);
            if (onLayout != null && onLayout.keyCode != UnityKey.None && onLayout.keyCode != UnityKey.IMESelected) return onLayout.keyCode;
        }
        catch { /* keyboard not ready yet */ }
        return TryParseKeyName(part, out k) ? k : UnityKey.None;
    }

    /// <summary>Input System control path of a key, e.g. Key.Digit1 -> "&lt;Keyboard&gt;/1", MouseKey.Back -> "&lt;Mouse&gt;/backButton".</summary>
    public static string PathOf(InputKey k)
    {
        if (k.IsMouse)
            return k.MouseButton switch
            {
                MouseKey.Left => "<Mouse>/leftButton",
                MouseKey.Right => "<Mouse>/rightButton",
                MouseKey.Middle => "<Mouse>/middleButton",
                MouseKey.Back => "<Mouse>/backButton",
                MouseKey.Forward => "<Mouse>/forwardButton",
                _ => "",
            };
        var n = k.KeyboardKey.ToString();
        if (n.StartsWith("Digit") && n.Length == 6) n = n.Substring(5);
        else n = char.ToLowerInvariant(n[0]) + n.Substring(1);
        return "<Keyboard>/" + n;
    }

    /// <summary>Key from an Input System control path like "&lt;Keyboard&gt;/f", "&lt;Keyboard&gt;/leftCtrl" or
    /// "&lt;Mouse&gt;/backButton".</summary>
    public static InputKey KeyFromPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return default;
        if (path.StartsWith("<Mouse>/", StringComparison.OrdinalIgnoreCase))
        {
            var n = path.Substring("<Mouse>/".Length).TrimEnd('*').ToLowerInvariant();
            return n switch
            {
                "leftbutton" or "left" or "button1" => new InputKey(MouseKey.Left),
                "rightbutton" or "right" or "button2" => new InputKey(MouseKey.Right),
                "middlebutton" or "middle" or "button3" => new InputKey(MouseKey.Middle),
                "backbutton" or "back" or "button4" => new InputKey(MouseKey.Back),
                "forwardbutton" or "forward" or "button5" => new InputKey(MouseKey.Forward),
                _ => default,
            };
        }
        if (!path.StartsWith("<Keyboard>/", StringComparison.OrdinalIgnoreCase)) return default;
        var name = path.Substring("<Keyboard>/".Length).TrimEnd('*');
        if (name.Length == 1 && char.IsDigit(name[0])) name = "Digit" + name;
        var k = name.ToLowerInvariant() switch
        {
            "ctrl" => UnityKey.LeftCtrl,
            "shift" => UnityKey.LeftShift,
            "alt" => UnityKey.LeftAlt,
            "anykey" => UnityKey.None,
            _ => TryParseKeyName(name, out var found) ? found : UnityKey.None,
        };
        return new InputKey(k);
    }

    public static bool IsModifier(InputKey k) => k.IsModifier;

    /// <summary>Pressed this frame with exactly these modifiers (for the mod's own global hotkeys).</summary>
    public bool PressedExactly(Keyboard kb)
    {
        var ctrl = kb != null && kb.ctrlKey.isPressed;
        var shift = kb != null && kb.shiftKey.isPressed;
        var alt = kb != null && kb.altKey.isPressed;
        return Valid && Key.WasPressedThisFrame && ctrl == Ctrl && shift == Shift && alt == Alt;
    }

    /// <summary>Pressed this frame with at least these modifiers.</summary>
    public bool PressedWith(Keyboard kb)
    {
        var ctrl = kb != null && kb.ctrlKey.isPressed;
        var shift = kb != null && kb.shiftKey.isPressed;
        var alt = kb != null && kb.altKey.isPressed;
        return Valid && Key.WasPressedThisFrame && (!Ctrl || ctrl) && (!Shift || shift) && (!Alt || alt);
    }
}

/// <summary>A modifier setting: "Ctrl", "Shift", "Alt", or any single key name / layout character.</summary>
public readonly struct Modifier
{
    public readonly string Name;   // "ctrl" / "shift" / "alt" / "key" / null (off)
    public readonly InputKey Key;  // for "key" (a keyboard key or a mouse button)
    public bool Valid => Name != null;

    private Modifier(string name, InputKey key) { Name = name; Key = key; }

    public static Modifier Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;
        var t = text.Trim().ToLowerInvariant();
        switch (t)
        {
            case "ctrl": case "control": return new Modifier("ctrl", default);
            case "shift": return new Modifier("shift", default);
            case "alt": return new Modifier("alt", default);
        }
        var c = Chord.Parse(text);
        return c.Valid ? new Modifier("key", c.Key) : default;
    }

    public bool Held(Keyboard kb) => Name switch
    {
        "ctrl" => kb != null && kb.ctrlKey.isPressed,
        "shift" => kb != null && kb.shiftKey.isPressed,
        "alt" => kb != null && kb.altKey.isPressed,
        "key" => Key.IsPressed,
        _ => false,
    };

    /// <summary>Input System control path for a binding (e.g. "&lt;Keyboard&gt;/ctrl").</summary>
    public string Path => Name switch
    {
        "ctrl" => "<Keyboard>/ctrl",
        "shift" => "<Keyboard>/shift",
        "alt" => "<Keyboard>/alt",
        "key" => Chord.PathOf(Key),
        _ => null,
    };

    public bool In(Chord c) => Name switch
    {
        "ctrl" => c.Ctrl,
        "shift" => c.Shift,
        "alt" => c.Alt,
        "key" => c.Key.Equals(Key),
        _ => false,
    };

    public override string ToString() => Name == "key" ? Key.ToString() : Name ?? "(off)";
}

/// <summary>
/// Key names as printed on the player's keyboard. "Auto" asks the system's layout (Unity's display names); a chosen
/// layout (profile KeyboardLayout: QWERTY, AZERTY, QWERTZ) uses its own table, so the editor shows the right
/// characters even when the system reports another layout. Profiles always store Unity key names (physical keys).
/// </summary>
public static class KeyNames
{
    public static readonly string[] Layouts = { "Auto", "QWERTY", "AZERTY", "QWERTZ" };

    private static readonly Dictionary<Key, string> Qwerty = new()
    {
        [Key.Backquote] = "`", [Key.Minus] = "-", [Key.Equals] = "=", [Key.LeftBracket] = "[", [Key.RightBracket] = "]",
        [Key.Backslash] = "\\", [Key.Semicolon] = ";", [Key.Quote] = "'", [Key.Comma] = ",", [Key.Period] = ".", [Key.Slash] = "/",
        [Key.OEM1] = "\\",
    };
    private static readonly Dictionary<Key, string> Azerty = new()
    {
        [Key.Backquote] = "²", [Key.Minus] = ")", [Key.Equals] = "=", [Key.LeftBracket] = "^", [Key.RightBracket] = "$",
        [Key.Backslash] = "*", [Key.Semicolon] = "M", [Key.Quote] = "Ù", [Key.Comma] = ";", [Key.Period] = ":", [Key.Slash] = "!",
        [Key.OEM1] = "<", [Key.Q] = "A", [Key.W] = "Z", [Key.A] = "Q", [Key.Z] = "W", [Key.M] = ",",
    };
    private static readonly Dictionary<Key, string> Qwertz = new()
    {
        [Key.Backquote] = "^", [Key.Minus] = "ß", [Key.Equals] = "´", [Key.LeftBracket] = "Ü", [Key.RightBracket] = "+",
        [Key.Backslash] = "#", [Key.Semicolon] = "Ö", [Key.Quote] = "Ä", [Key.Comma] = ",", [Key.Period] = ".", [Key.Slash] = "-",
        [Key.OEM1] = "<", [Key.Y] = "Z", [Key.Z] = "Y",
    };
    // Characters typed on AZERTY's digit row (unshifted): accepted in profiles, shown as the digit.
    private static readonly Dictionary<string, Key> AzertyDigits = new()
    {
        ["&"] = Key.Digit1, ["é"] = Key.Digit2, ["\""] = Key.Digit3, ["'"] = Key.Digit4, ["("] = Key.Digit5,
        ["-"] = Key.Digit6, ["è"] = Key.Digit7, ["_"] = Key.Digit8, ["ç"] = Key.Digit9, ["à"] = Key.Digit0,
    };

    /// <summary>Set while the profile's keys are rewritten for a new layout.</summary>
    internal static string Override;

    /// <summary>The chosen layout ("Auto" when unset or unknown).</summary>
    public static string Layout
    {
        get
        {
            var l = Override ?? Engine.Profile?.KeyboardLayout;
            return Layouts.FirstOrDefault(x => string.Equals(x, l, StringComparison.OrdinalIgnoreCase)) ?? "Auto";
        }
    }

    /// <summary>Switch the profile to another layout, keeping every key on the same physical key: each chord is read
    /// with the current layout and written again with the new one (only a letter's written character changes).</summary>
    public static void SwitchLayout(Profile p, string next)
    {
        var prev = p.KeyboardLayout;
        p.MapKeys(text =>
        {
            Chord c;
            Override = prev;
            try { c = Chord.Parse(text); }
            finally { Override = null; }
            if (!c.Valid) return text;
            Override = next;
            try { return c.ToProfileString(); }
            finally { Override = null; }
        });
        p.KeyboardLayout = next;
        GameKeys.Forget();
    }

    /// <summary>The layout the system reports (Unity's keyboard layout name), for the editor.</summary>
    public static string SystemLayout
    {
        get { try { return Keyboard.current?.keyboardLayout ?? "?"; } catch { return "?"; } }
    }

    private static Dictionary<Key, string> Table(string layout) => layout switch
    {
        "QWERTY" => Qwerty, "AZERTY" => Azerty, "QWERTZ" => Qwertz, _ => null,
    };

    /// <summary>The mouse button's name as printed in the editor: Mouse 1 (left), Mouse 2 (right), Mouse 3 (middle),
    /// Mouse 4 (back) and Mouse 5 (forward).</summary>
    public static string MouseName(MouseKey key) => key switch
    {
        MouseKey.Left => "Mouse 1",
        MouseKey.Right => "Mouse 2",
        MouseKey.Middle => "Mouse 3",
        MouseKey.Back => "Mouse 4",
        MouseKey.Forward => "Mouse 5",
        _ => "-",
    };

    /// <summary>The profile.json form of a mouse button: Mouse1..Mouse5.</summary>
    public static string MouseProfileName(MouseKey key) => key switch
    {
        MouseKey.Left => "Mouse1",
        MouseKey.Right => "Mouse2",
        MouseKey.Middle => "Mouse3",
        MouseKey.Back => "Mouse4",
        MouseKey.Forward => "Mouse5",
        _ => "",
    };

    /// <summary>Read a mouse button name from a profile/chord part: Mouse4, MouseBack, MouseLeft, LMB...</summary>
    public static bool TryParseMouse(string part, out MouseKey key)
    {
        key = MouseKey.None;
        if (string.IsNullOrEmpty(part)) return false;
        var n = new string(part.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        switch (n)
        {
            case "mouse1": case "mouseleft": case "leftmouse": case "mouseleftbutton": case "lmb":
                key = MouseKey.Left; return true;
            case "mouse2": case "mouseright": case "rightmouse": case "mouserightbutton": case "rmb":
                key = MouseKey.Right; return true;
            case "mouse3": case "mousemiddle": case "middlemouse": case "mousemiddlebutton": case "mmb":
                key = MouseKey.Middle; return true;
            case "mouse4": case "mouseback": case "backmouse": case "mousebackbutton":
                key = MouseKey.Back; return true;
            case "mouse5": case "mouseforward": case "forwardmouse": case "mouseforwardbutton":
                key = MouseKey.Forward; return true;
            default:
                return false;
        }
    }

    /// <summary>The key's name for badges and labels (letters upper case).</summary>
    public static string Of(InputKey key)
    {
        if (key.IsMouse) return MouseName(key.MouseButton);
        return Of(key.KeyboardKey);
    }

    /// <summary>The key's name for badges and labels (letters upper case).</summary>
    public static string Of(Key key)
    {
        if (key == Key.None) return "-";
        var table = Table(Layout);
        if (table != null)
        {
            if (table.TryGetValue(key, out var t)) return t;
            if (key >= Key.A && key <= Key.Z) return key.ToString();
            if (key >= Key.Digit1 && key <= Key.Digit0) return key == Key.Digit0 ? "0" : ((int)(key - Key.Digit1) + 1).ToString();
        }
        else
        {
            try
            {
                var d = Keyboard.current?[key]?.displayName;
                if (!string.IsNullOrEmpty(d)) return d.Length <= 2 ? d.ToUpperInvariant() : d;
            }
            catch { /* cosmetic */ }
        }
        var n = key.ToString();
        if (n.StartsWith("Digit") && n.Length == 6) return n.Substring(5);
        if (n.StartsWith("Numpad")) return "Num " + n.Substring(6);
        return n;
    }

    /// <summary>
    /// How a key is written to profile.json. A single letter there is read as the character on the player's layout
    /// ("A" on AZERTY is the key left of Z), so a letter key is written as its layout character; everything else as
    /// its Unity name (Digit1, Semicolon, F10...), which has one meaning on every layout.
    /// </summary>
    public static string ProfileName(InputKey key) => key.IsMouse ? MouseProfileName(key.MouseButton) : ProfileName(key.KeyboardKey);

    /// <summary>
    /// How a key is written to profile.json. A single letter there is read as the character on the player's layout
    /// ("A" on AZERTY is the key left of Z), so a letter key is written as its layout character; everything else as
    /// its Unity name (Digit1, Semicolon, F10...), which has one meaning on every layout.
    /// </summary>
    public static string ProfileName(Key key)
    {
        if (key >= Key.A && key <= Key.Z)
        {
            var shown = Of(key);
            if (shown.Length == 1 && Chord.ParseKey(shown) == key) return shown;
        }
        return key.ToString();
    }

    /// <summary>A key from a character of the chosen layout (None when the layout is Auto or the character unknown).</summary>
    public static Key Find(string text)
    {
        if (string.IsNullOrEmpty(text)) return Key.None;
        var layout = Layout;
        var table = Table(layout);
        if (table == null) return Key.None;
        foreach (var (k, v) in table)
            if (string.Equals(v, text, StringComparison.OrdinalIgnoreCase)) return k;
        if (layout == "AZERTY" && AzertyDigits.TryGetValue(text.ToLowerInvariant(), out var d)) return d;
        if (text.Length == 1 && char.IsDigit(text[0])) return text[0] == '0' ? Key.Digit0 : Key.Digit1 + (text[0] - '1');
        if (text.Length == 1 && char.IsLetter(text[0]) && Enum.TryParse(text, true, out Key letter)) return letter;
        return Key.None;
    }
}
