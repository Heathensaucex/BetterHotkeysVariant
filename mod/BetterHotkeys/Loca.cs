// The game's own translated texts (unit, ability, upgrade and research names), read through the game's
// localization service. No hook: the service is read from the game's own service reference (the static one of
// LocalizationFontReplaceBinding), set from the main menu on. Read-only, local
// display only.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using KingArt.Localization.Public;

namespace BetterHotkeys;

public static class Loca
{
    private static ILocalizationService _service;
    private static float _nextTry;
    private static readonly Dictionary<string, string> Cache = new();

    public static bool Ready
    {
        get
        {
            if (_service != null && !_service.WasCollected) return true;
            if (UnityEngine.Time.realtimeSinceStartup < _nextTry) return false;
            _nextTry = UnityEngine.Time.realtimeSinceStartup + 2f;
            try
            {
                var s = KingArt.Ui.Public.MVVM.LocalizationFontReplaceBinding._localizationServiceReference?.Value;
                if (s != null)
                {
                    _service = s;
                    _table = IntPtr.Zero;
                    _tableTried = false;
                    Cache.Clear();
                    Plugin.Dbg("Loca: found the game's localization service.");
                    return true;
                }
            }
            catch (Exception e) { Plugin.Dbg($"Loca: {e.Message}"); }
            return false;
        }
    }

    /// <summary>The game's current text language id (e.g. "zh-TW"), for the mod's "Auto" UI language.</summary>
    public static string CurrentLanguageId
    {
        get
        {
            try { return Ready && _service != null ? _service.CurrentTextLanguage?.LanguageId : null; }
            catch { return null; }
        }
    }

    /// <summary>The game's current text language display name.</summary>
    public static string CurrentLanguageName
    {
        get
        {
            try { return Ready && _service != null ? _service.CurrentTextLanguage?.LanguageDisplayName : null; }
            catch { return null; }
        }
    }

    /// <summary>The translated text of a loca key, or null when the game has none (or isn't ready yet).</summary>
    public static string Text(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !Ready) return null;
        if (Cache.TryGetValue(key, out var t)) return t;
        t = Raw(key);
        if (string.IsNullOrWhiteSpace(t) || t == key || t.StartsWith("#", StringComparison.Ordinal)) t = null;
        Cache[key] = t;
        return t;
    }

    private static bool _diagnosed;

    // The public Localize can't be called through the interop (its TextReplacement array type fails to load), so
    // the text comes from the service's own text table (LocalizationTextManager: HasKey, LocalizeString), reached
    // with IL2CPP's native calls by name. No reference to the game's internal localization assembly: builds that
    // referenced it crashed the game while loading a battle.
    private static IntPtr _table, _hasKey, _localize;
    private static bool _tableTried;

    private static void FindTable()
    {
        _tableTried = true;
        try
        {
            var obj = _service.Pointer;
            var cls = IL2CPP.il2cpp_object_get_class(obj);
            var name = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(cls));
            var field = IL2CPP.il2cpp_class_get_field_from_name(cls, "_textManager");
            var table = field == IntPtr.Zero ? IntPtr.Zero : IL2CPP.il2cpp_field_get_value_object(field, obj);
            if (table != IntPtr.Zero)
            {
                var tcls = IL2CPP.il2cpp_object_get_class(table);
                _hasKey = IL2CPP.il2cpp_class_get_method_from_name(tcls, "HasKey", 2);
                _localize = IL2CPP.il2cpp_class_get_method_from_name(tcls, "LocalizeString", 3);
                if (_hasKey != IntPtr.Zero && _localize != IntPtr.Zero)
                {
                    IL2CPP.il2cpp_gchandle_new(table, false); // keep it alive for the session
                    _table = table;
                }
            }
            Plugin.L.LogInfo($"Loca: service class {name}, text table {(_table != IntPtr.Zero ? "found" : "not found")}.");
        }
        catch (Exception e) { Plugin.L.LogInfo($"Loca: no text table ({e.GetType().Name}: {e.Message})."); }
    }

    private static unsafe IntPtr Call(IntPtr method, IntPtr a, IntPtr b, bool flag, bool withB)
    {
        var f = flag ? (byte)1 : (byte)0;
        var args = stackalloc IntPtr[3];
        args[0] = a;
        if (withB) { args[1] = b; args[2] = (IntPtr)(&f); }
        else args[1] = (IntPtr)(&f);
        var exc = IntPtr.Zero;
        var r = IL2CPP.il2cpp_runtime_invoke(method, _table, (void**)args, ref exc);
        if (exc != IntPtr.Zero) throw new InvalidOperationException("the game's text table threw");
        return r;
    }

    private static unsafe string Raw(string key)
    {
        if (!_tableTried) FindTable();
        if (_table == IntPtr.Zero) return null;
        try
        {
            var k = IL2CPP.ManagedStringToIl2Cpp(key);
            // HasKey first: LocalizeString notes unknown keys as missing. Returns a boxed bool.
            var has = Call(_hasKey, k, IntPtr.Zero, true, false);
            if (has == IntPtr.Zero || *(bool*)IL2CPP.il2cpp_object_unbox(has) == false) return null;
            var t = IL2CPP.Il2CppStringToManaged(Call(_localize, k, IL2CPP.ManagedStringToIl2Cpp(""), true, true));
            if (!_diagnosed) { _diagnosed = true; Plugin.L.LogInfo($"Loca: '{key}' -> '{t}'."); }
            return t;
        }
        catch (Exception e)
        {
            Plugin.L.LogInfo($"Loca: text table failed ({e.Message}); names stay as data names.");
            _table = IntPtr.Zero;
            return null;
        }
    }

    /// <summary>The first key that translates, else the fallback.</summary>
    public static string First(string fallback, params string[] keys)
    {
        foreach (var k in keys)
        {
            var t = Text(k);
            if (t != null && Clean(t) != "") return Clean(t); // an empty translation: try the next key
        }
        return fallback;
    }

    // Translated names can carry TMP rich-text tags; keep sorting sane.
    private static string Clean(string t) => System.Text.RegularExpressions.Regex.Replace(t, "<[^>]+>", "").Trim();
}
