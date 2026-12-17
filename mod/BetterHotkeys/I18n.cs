// The mod's own editor texts in the player's language. The game's unit, ability and upgrade names come from the
// game's localization (Loca); this is only the text the mod itself writes. "Auto" follows the game's text language,
// and the profile's UiLanguage ("Auto" / "English" / "繁體中文") can force one. Unknown texts stay in English.
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterHotkeys;

public static class I18n
{
    public const string Auto = "Auto", English = "English", TraditionalChinese = "繁體中文";
    public static readonly string[] Options = { Auto, English, TraditionalChinese };

    /// <summary>The next language option: Auto -> English -> 繁體中文 -> Auto.</summary>
    public static string Next(string current) => Options[((IsChinese(current) ? 2 : IsEnglish(current) ? 1 : 0) + 1) % Options.Length];

    /// <summary>The shown name of the option (Auto shows the game's language when it is known).</summary>
    public static string Display(string current)
    {
        if (IsChinese(current)) return TraditionalChinese;
        if (IsEnglish(current)) return English;
        var game = GameLanguageName();
        return T(Auto) + (string.IsNullOrEmpty(game) ? "" : $" ({game})");
    }

    public static bool IsEnglish(string s) => !string.IsNullOrWhiteSpace(s) &&
        (string.Equals(s.Trim(), "english", StringComparison.OrdinalIgnoreCase) || string.Equals(s.Trim(), "en", StringComparison.OrdinalIgnoreCase) ||
         s.Trim().StartsWith("en-", StringComparison.OrdinalIgnoreCase) || s.Trim().StartsWith("en_", StringComparison.OrdinalIgnoreCase));

    public static bool IsChinese(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        if (t.Contains("繁體", StringComparison.Ordinal) || t.Contains("正體", StringComparison.Ordinal)) return true;
        if (string.Equals(t, "traditional chinese", StringComparison.OrdinalIgnoreCase)) return true;
        var code = t.ToLowerInvariant().Replace("-", "").Replace("_", "");
        return code.StartsWith("zh") && (code.Contains("tw") || code.Contains("hant") || code.Contains("hk") || code.Contains("mo") || code.Contains("cht"));
    }

    private static string _gameLang;
    private static float _gameLangAt;
    private static float _gameLangCheckedAt;

    /// <summary>The game's own text language id, for "Auto".</summary>
    private static string GameLanguageId()
    {
        var now = UnityEngine.Time.realtimeSinceStartup;
        if (now < _gameLangAt) return _gameLang;
        _gameLangAt = now + 1f;
        string id = null;
        try { id = Loca.CurrentLanguageId; } catch { /* not loaded */ }
        if (id == null)
        {
            try
            {
                var sys = UnityEngine.Application.systemLanguage;
                if (sys == UnityEngine.SystemLanguage.ChineseTraditional) id = "zh-Hant";
                else if (sys == UnityEngine.SystemLanguage.ChineseSimplified) id = "zh-Hans";
            }
            catch { /* no system language */ }
        }
        _gameLang = id;
        _gameLangCheckedAt = now;
        return id;
    }

    private static string GameLanguageName()
    {
        try
        {
            var name = Loca.CurrentLanguageName;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { /* not loaded */ }
        return GameLanguageId();
    }

    /// <summary>True when the mod's own texts are shown in Traditional Chinese now.</summary>
    public static bool Chinese
    {
        get
        {
            var pref = Engine.Profile?.UiLanguage;
            if (IsEnglish(pref)) return false;
            if (IsChinese(pref)) return true;
            return IsChinese(GameLanguageId()) || (Loca.CurrentLanguageName != null && (Loca.CurrentLanguageName.Contains("繁體") || Loca.CurrentLanguageName.Contains("Traditional", StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>Translate one of the mod's own texts (or a mixed label with its English parts); unknown text is kept.</summary>
    public static string T(string text)
    {
        if (string.IsNullOrEmpty(text) || !Chinese) return text;
        if (Zh.TryGetValue(text, out var exact)) return exact;
        foreach (var (en, zh) in Fragments)
            if (text.Contains(en, StringComparison.Ordinal)) text = text.Replace(en, zh, StringComparison.Ordinal);
        return text;
    }

    private static readonly Dictionary<string, string> Zh = new(StringComparer.Ordinal)
    {
        // Window
        ["Global"] = "全域",
        ["Units & buildings"] = "單位與建築",
        ["Close (Esc)"] = "關閉 (Esc)",
        ["modifier, key or mouse button"] = "修飾鍵、按鍵或滑鼠按鍵",
        ["key, mouse button or chord (with Ctrl / Shift / Alt)"] = "按鍵、滑鼠按鍵或組合鍵（Ctrl / Shift / Alt）",
        ["Clear"] = "清除",
        ["Cancel"] = "取消",
        // Segments / options
        ["Default"] = "預設",
        ["Quick-cast"] = "快速施放",
        ["Click to confirm"] = "點擊確認",
        ["On"] = "開啟",
        ["Off"] = "關閉",
        ["All units"] = "所有單位",
        ["Closest unit (to the target)"] = "最接近目標的單位",
        ["One unit per press (in turn)"] = "每次一隻，依序輪流",
        ["Game default"] = "遊戲預設",
        ["Closest unit"] = "最近單位",
        ["All"] = "全部",
        ["Auto"] = "自動",
        ["English"] = "English",
        ["繁體中文"] = "繁體中文",
        // Units tab
        ["The game's unit data isn't loaded yet."] = "遊戲的單位資料尚未載入。",
        ["   BUILDINGS"] = "   建築",
        ["Pick a unit or a building in the list (or select one in game) to edit its card."] = "在列表中選擇一個單位或建築（或在遊戲中選取一個）來編輯它的卡片。",
        ["Building"] = "建築",
        ["Click a button of the card."] = "點擊卡片上的一個按鈕。",
        ["WARGEAR"] = "裝備",
        ["RESEARCH"] = "研究",
        ["Wargear"] = "裝備",
        ["This unit has no wargear."] = "此單位沒有裝備。",
        ["UPGRADE PLAN"] = "升級計畫",
        ["unbound: set it in the Global tab"] = "未綁定：請在「全域」分頁設定",
        ["Plan 1"] = "計畫 1",
        ["Plan 1 · 2 · 3"] = "計畫 1 · 2 · 3",
        ["Clear plan"] = "清除計畫",
        ["Research to buildings"] = "建築研究",
        ["Upgrades"] = "升級",
        ["Upgrade"] = "升級",
        ["Production"] = "生產",
        ["Research"] = "研究",
        ["Build Menu"] = "建造選單",
        ["Empty"] = "空",
        ["Structure"] = "建築",
        ["The game data has no build menu for this faction. Its keys are the same as every faction's:"] = "遊戲資料中沒有此陣營的建造選單。其按鍵與所有陣營相同：",
        ["Click a slot of the build menu."] = "點擊建造選單中的一個欄位。",
        ["No ability"] = "沒有技能",
        ["No slot offers it: the plan's key skips it."] = "沒有欄位提供它：計畫的按鍵會跳過它。",
        ["Ability"] = "技能",
        ["Hide"] = "隱藏",
        ["Show"] = "顯示",
        // Inspector
        ["Hotkeys"] = "快捷鍵",
        ["Cast mode"] = "施放模式",
        ["Auto-cast at spawn"] = "出生時自動施放",
        ["Ability multicast"] = "技能多重施放",
        ["Reset"] = "重設",
        ["Passive ability · no key"] = "被動技能 · 沒有按鍵",
        ["Weapon · no key"] = "武器 · 沒有按鍵",
        ["Reset to the game's key"] = "重設為遊戲按鍵",
        ["Reset to the slot's key"] = "重設為欄位按鍵",
        ["Reset to the place's key"] = "重設為該位置按鍵",
        ["Reset to the menu's key"] = "重設為選單按鍵",
        ["Upgrade place · every building"] = "升級位置 · 所有建築",
        ["Upgrade place · the game has no key"] = "升級位置 · 遊戲沒有按鍵",
        ["Wargear menu · every unit"] = "裝備選單 · 所有單位",
        ["Wargear menu · the game has no key"] = "裝備選單 · 遊戲沒有按鍵",
        ["Mod hotkey · every unit"] = "模組快捷鍵 · 所有單位",
        ["This unit only"] = "僅此單位",
        ["Game command · every unit"] = "遊戲指令 · 所有單位",
        ["The game has no key for it"] = "遊戲沒有為它設定按鍵",
        // Global tab
        ["Default unit card"] = "預設單位卡",
        ["Mod hotkeys"] = "模組快捷鍵",
        ["Open this editor"] = "開啟此編輯器",
        ["Select closest idle builder"] = "選取最接近游標的閒置建造者",
        ["Select all army"] = "選取全部軍隊",
        ["Deploy first reserve"] = "部署第一個預備隊",
        ["Buy upgrade plan"] = "購買升級計畫",
        ["Buy upgrade plan 2"] = "購買升級計畫 2",
        ["Buy upgrade plan 3"] = "購買升級計畫 3",
        ["Aggressive stance"] = "侵略姿態",
        ["Defensive stance"] = "防禦姿態",
        ["Hold position"] = "固守位置",
        ["Mod modifiers"] = "模組修飾鍵",
        ["Auto-cast toggle"] = "自動施放切換",
        ["Remove from control group"] = "從控制群組移除",
        ["Buildings"] = "建築",
        ["Defaults"] = "預設值",
        ["Game hotkeys"] = "遊戲快捷鍵",
        ["The game's keys aren't loaded yet (they are once a battle has started)."] = "遊戲按鍵尚未載入（開始戰鬥後才會載入）。",
        ["Reset to game's hotkeys"] = "重設為遊戲快捷鍵",
        ["Game key"] = "遊戲按鍵",
        ["Retreat"] = "撤退",
        ["Reinforce"] = "增援",
        ["Attack move"] = "攻擊移動",
        ["Halt"] = "停止",
        ["Melee / ranged"] = "近戰／射擊",
        ["Attach to hero"] = "附屬於英雄",
        ["Attach"] = "附屬",
        ["Melee / ranged (every unit)"] = "近戰／射擊（所有單位）",
        ["Attach to hero (every unit)"] = "附屬於英雄（所有單位）",
        ["Keyboard layout: QWERTY"] = "鍵盤配置：QWERTY",
        ["Keyboard layout: AZERTY"] = "鍵盤配置：AZERTY",
        ["Keyboard layout: QWERTZ"] = "鍵盤配置：QWERTZ",
        ["Quick-cast by default: on"] = "預設快速施放：開啟",
        ["Quick-cast by default: off"] = "預設快速施放：關閉",
        ["Quick-cast attack-move: on"] = "快速攻擊移動：開啟",
        ["Quick-cast attack-move: off"] = "快速攻擊移動：關閉",
        ["Deploy reserve at the cursor: on"] = "在游標處部署預備隊：開啟",
        ["Deploy reserve at the cursor: off"] = "在游標處部署預備隊：關閉",
        ["Box select leaves builders out (with army units): on"] = "框選時排除建造者（與軍隊同時選取）：開啟",
        ["Box select leaves builders out (with army units): off"] = "框選時排除建造者（與軍隊同時選取）：關閉",
        ["Ability multicast (several selected units have it): All units"] = "技能多重施放（多個選取單位擁有時）：所有單位",
        ["Ability multicast (several selected units have it): Closest unit (to the target)"] = "技能多重施放（多個選取單位擁有時）：最接近目標的單位",
        ["Ability multicast (several selected units have it): One unit per press (in turn)"] = "技能多重施放（多個選取單位擁有時）：每次一隻，依序輪流",
        ["Ability multicast (several selected units have it): Game default"] = "技能多重施放（多個選取單位擁有時）：遊戲預設",
        ["Control groups: Several per unit"] = "控制群組：可加入多個群組",
        ["Control groups: One per unit (game)"] = "控制群組：每個單位一個（遊戲）",
        ["Idle builder hotkey: all idle builders"] = "閒置建造者快捷鍵：所有閒置建造者",
        ["Idle builder hotkey: one per press (nearest first)"] = "閒置建造者快捷鍵：每次一個（由最近開始）",
        ["Idle builders selected: all builders"] = "選取的閒置建造者：所有建造者",
        ["Idle builders selected: repair-capable only"] = "選取的閒置建造者：僅可維修者",
        ["Editor language: English"] = "編輯器語言：English",
        ["Editor language: 繁體中文"] = "編輯器語言：繁體中文",
        ["Editor language: Auto"] = "編輯器語言：自動",
        // Key capture
        ["Press the modifier, key or mouse button now."] = "請按下修飾鍵、按鍵或滑鼠按鍵。",
        ["Press the key, mouse button or chord (with Ctrl / Shift / Alt) now."] = "請按下按鍵、滑鼠按鍵或組合鍵（Ctrl / Shift / Alt）。",
        // Stats / tooltip section labels (the dynamic stat lines themselves stay in the game's language).
        ["Weapons (per squad, before armor)"] = "武器（每小隊，未計護甲）",
        ["Wargear weapons (per model)"] = "裝備武器（每模型）",
        ["Hidden modifiers"] = "隱藏修正",
        ["Upkeep: "] = "維持費：",
        ["Damage per minute"] = "每分鐘傷害",
        ["Upgrade effects"] = "升級效果",
        ["System data"] = "系統資料",
        ["Simulation data"] = "模擬資料",
        ["Shared simulation data"] = "共用模擬資料",
        ["Weapon simulation data dict"] = "武器模擬資料",
        ["Veterancy simulation data"] = "老練度模擬資料",
        ["Charge refill cooldown"] = "充能恢復冷卻",
        ["Max health"] = "最大生命值",
        ["Needs: "] = "需求：",
        ["all targets"] = "所有目標",
        ["per hit"] = "每次命中",
        ["only while moving"] = "僅移動時",
        ["on hit: "] = "命中時：",
    };

    // Longest first: mixed labels (a count, a slot, a unit name) keep their own parts and get the mod's words.
    private static readonly (string en, string zh)[] Fragments = new[]
    {
        ("): only one of each works", ")：每組只會生效一個"),
        ("keys you set on it", "你為它設定的按鍵"),
        ("key conflicts", "按鍵衝突"),
        ("Key conflicts (", "按鍵衝突 ("),
        (" set</color>", " 項設定</color>"),
        (" · every building", " · 所有建築"),
        (" · every build menu", " · 所有建造選單"),
        (" · every unit", " · 所有單位"),
        (" · every faction", " · 所有陣營"),
        (" · the game has no key", " · 遊戲沒有按鍵"),
        (" · passive", " · 被動"),
        (" only", " 專屬"),
        ("Press the ", "請按下"),
        (" now.", "。"),
        ("modifier, key or mouse button", "修飾鍵、按鍵或滑鼠按鍵"),
        ("key, mouse button or chord (with Ctrl / Shift / Alt)", "按鍵、滑鼠按鍵或組合鍵（Ctrl / Shift / Alt）"),
        ("Auto (system: ", "自動（系統："),
        ("Editor language: ", "編輯器語言："),
        ("Keyboard layout: ", "鍵盤配置："),
        ("Quick-cast by default: ", "預設快速施放："),
        ("Quick-cast attack-move: ", "快速攻擊移動："),
        ("Ability multicast (several selected units have it): ", "技能多重施放（多個選取單位擁有時）："),
        ("Control groups: ", "控制群組："),
        ("Deploy reserve at the cursor: ", "在游標處部署預備隊："),
        ("Box select leaves builders out (with army units): ", "框選時排除建造者（與軍隊同時選取）："),
        ("Idle builder hotkey: ", "閒置建造者快捷鍵："),
        ("Idle builders selected: ", "選取的閒置建造者："),
        ("Order slot ", "指令欄位 "),
        ("Research slot ", "研究欄位 "),
        ("Production slot ", "生產欄位 "),
        ("Build menu slot ", "建造選單欄位 "),
        ("Upgrade place", "升級位置"),
        ("Card slot", "卡片欄位"),
        ("Slot ", "欄位 "),
        (" buys it", " 購買"),
        (" has no key yet (Global tab)", " 尚未設定按鍵（全域分頁）"),
    }.OrderByDescending(f => f.Item1.Length).ToArray();
}
