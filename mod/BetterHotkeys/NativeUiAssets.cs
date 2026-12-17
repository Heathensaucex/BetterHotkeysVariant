using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.U2D;
using UnityEngine.UI;

namespace BetterHotkeys;

/// <summary>Opt-in helpers to resolve Dawn of War IV UI sprites safely with fallback to standard mod colors/sprites.</summary>
public static class NativeUiAssets
{
    private static readonly Dictionary<string, Sprite> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static List<SpriteAtlas> _atlases;

    public static bool Enabled { get; set; } = true;

    public static void ClearCache()
    {
        foreach (var k in Cache.Where(kv => kv.Value == null || kv.Value.WasCollected).Select(kv => kv.Key).ToList())
            Cache.Remove(k);
        _atlases = null;
    }

    public static Sprite TrySprite(params string[] names)
    {
        if (!Enabled || names == null) return null;
        foreach (var raw in names)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var name = raw;
            string atlas = null;
            var cut = name.LastIndexOf("$$", StringComparison.Ordinal);
            if (cut >= 0) { atlas = name.Substring(0, cut); name = name.Substring(cut + 2); }

            if (Cache.TryGetValue(name, out var cached) && (cached == null || !cached.WasCollected))
                return cached;

            Sprite found = null;
            if (!string.IsNullOrEmpty(atlas))
            {
                try { found = KingArt.Ui.Public.MVVM.ImageBinding.SpriteAtlasPool?.Retrieve(atlas)?.GetSprite(name); }
                catch { /* fallback below */ }
            }

            if (found == null)
            {
                try
                {
                    _atlases ??= Resources.FindObjectsOfTypeAll<SpriteAtlas>().Where(a => a != null).ToList();
                    foreach (var a in _atlases)
                    {
                        if (a == null || a.WasCollected) continue;
                        var sp = a.GetSprite(name);
                        if (sp != null) { found = sp; break; }
                    }
                }
                catch { /* fallback below */ }
            }

            if (found == null)
            {
                try
                {
                    found = Resources.FindObjectsOfTypeAll<Sprite>()
                        .FirstOrDefault(sp => sp != null && !sp.WasCollected && string.Equals(sp.name, name, StringComparison.OrdinalIgnoreCase));
                }
                catch { /* fallback below */ }
            }

            Cache[name] = found;
            if (found != null) return found;
        }
        return null;
    }

    public static void ApplySpriteOrFallback(Image img, Color fallbackColor, params string[] spriteNames)
    {
        if (img == null) return;
        var sp = TrySprite(spriteNames);
        if (sp != null)
        {
            img.sprite = sp;
            img.type = sp.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        }
        else
        {
            img.sprite = null;
            img.color = fallbackColor;
        }
    }
}