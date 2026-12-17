// In-game editor window (phase 3, minimal version). uGUI built at runtime, with the game's own font and sprites
// (ability / upgrade icons resolved by name through the game's loaded SpriteAtlases; HUD frame sprites by name).
// Opened with Editor.OpenKey in dow4.betterhotkeys.cfg (default Ctrl+Shift+F10). Every change is written to
// profile.json at once and applied live. While the window is open, the game's own input maps (except "UI")
// are switched off so key captures and clicks don't reach the battle; the battle itself keeps running.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.U2D;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BetterHotkeys;

public static class Editor
{
    internal static ConfigEntry<string> OpenKey;

    // Palette of the design mockups.
    private static readonly Dictionary<string, Button> _tabButtons = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Color Bg = Hex("14181D", 0.98f), Panel = Hex("222830"), Panel2 = Hex("2B323C"),
        Gold = Hex("E0A43A"), GoldLight = Hex("F2C26B"), Text = Hex("E6E8EA"), Dim = Hex("9AA3AD"), Warn = Hex("F08A4B"), Bad = Hex("E5484D"),
        GoldDark = Hex("2A2416"), HudGold = new(0.88f, 0.75f, 0.39f, 1f), Clear = new(0, 0, 0, 0);

    private static GameObject _root;
    private static RectTransform _body;
    private static TMP_FontAsset _font;
    private static bool _visible;
    private static List<string> _noSlot = new();
    private static string _tab = "global";
    private static string _unit;          // unit identifier shown
    private static string _slot;
    private static bool _editingResearchPlan;          // selected card slot
    private const bool _scopeUnit = true; // settings are this unit's (an ability's key and settings per unit)
    private static Action<Chord, bool> _capture; // (chord, isModifierOnly)
    private static bool _captureModifier;
    private static string _captureLabel;
    private static string _testCaptured; // test-only: the last chord captured by TestCapture
    private static int _captureStartedFrame;
    private static int _captureClosedFrame;
    private static readonly MouseKey[] AllMouseKeys = { MouseKey.Left, MouseKey.Right, MouseKey.Middle, MouseKey.Back, MouseKey.Forward };
    private static readonly List<InputActionMap> _disabledMaps = new();

    public static bool Visible => _visible;

    public static void CheckOpenKey(Keyboard kb)
    {
        var c = Chord.Parse(OpenKey?.Value);
        if (c.PressedExactly(kb)) { Show(true); return; }
        // Near miss: the key without the right modifiers (or the desktop took the exact chord).
        try
        {
            if (c.Valid && c.Key.WasPressedThisFrame)
                Plugin.L.LogInfo($"Editor key {c.Key} pressed, but the editor opens with {OpenKey.Value} " +
                                 $"(held: {(kb.ctrlKey.isPressed ? "Ctrl " : "")}{(kb.shiftKey.isPressed ? "Shift " : "")}{(kb.altKey.isPressed ? "Alt" : "")}).");
        }
        catch { /* unmapped key */ }
    }

    public static void OnKeys(Keyboard kb)
    {
        try
        {
            if (_capture != null) { Capture(kb); return; }
            if (kb.escapeKey.wasPressedThisFrame || Chord.Parse(OpenKey?.Value).PressedExactly(kb)) Show(false);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }

    /// <summary>Test host: close and destroy the editor's UI (the next copy of the mod builds its own).</summary>
    internal static void Unload()
    {
        if (_visible) Show(false);
        if (_root != null && !_root.WasCollected) Object.Destroy(_root);
        _root = null;
        _sprites = null;
        _atlases = null;
        _font = null;
    }

    private static void Show(bool on)
    {
        try
        {
            _visible = on;
            if (on)
            {
                if (_root == null || _root.WasCollected) Build();
                _root.SetActive(true);
                BlockGameInput(true);
                Bindings.ForgetAnywhere();
                GameKeys.Forget();
                _gameKeyText.Clear();
                if (_sprites != null) foreach (var k in _sprites.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) _sprites.Remove(k);
                _atlases = null;
                // The first time in this game instance: the Global tab, and the selected unit for the Units tab.
                // After that, it reopens where it was (tab, unit, slot, open sections, scroll positions).
                if (!_openedBefore)
                {
                    _openedBefore = true;
                    _tab = "global";
                    try
                    {
                        var main = GameState.Selection != null && !GameState.Selection.WasCollected ? GameState.Selection.MainSelection : -1;
                        var id = GameState.EntityIdentifier(main);
                        if (id != null && UnitCatalog.Get(id) != null) { _unit = id; _slot = null; _openFactions.Add(UnitCatalog.Get(id).Faction); }
                    }
                    catch { /* not in battle */ }
                }
                Refresh();
                Plugin.Dbg("Editor opened.");
            }
            else
            {
                _capture = null;
                SaveScroll();
                if (_root != null && !_root.WasCollected) _root.SetActive(false);
                BlockGameInput(false);
                Plugin.Dbg("Editor closed.");
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogError($"Editor: {e}");
            _visible = false;
            _capture = null;
            if (_root != null && !_root.WasCollected) _root.SetActive(false);
            BlockGameInput(false);
        }
    }

    // ---------- test hooks (the test harness only; no mouse there) ----------

    internal static void TestShow(string unit, string slot, string tab, string faction)
    {
        if (!_visible) Show(true);
        _tab = tab ?? (unit != null || slot != null ? "units" : "global");
        if (unit != null) { var u = UnitCatalog.Get(unit); _unit = u?.Id ?? UnitCatalog.ProfileOf(unit); if (u != null) _openFactions.Add(u.Faction); }
        if (faction != null) _openFactions.Add(faction);
        _slot = slot;
        Refresh();
    }

    private static string TestGrid()
    {
        var u = UnitCatalog.Get(_unit);
        if (u == null || u.IsBuilding) return "";
        var keys = PlannedAbilityKeys(u, Engine.Profile.PlanFor(u.Id, _plan).Where(x => !UnitCatalog.IsResearch(x)).ToList(), Engine.Profile);
        return string.Join(", ", WargearMenuGrid(u).Select((g, i) => $"'{g.up.Name}'@{g.col},{g.row} {ActionKey(Engine.Profile, $"InGameCommandsWargear/Wargear_Slot_{i}").text}")) +
               $"; slots shown {VisibleSlots(u).Count} of {u.SlotOptions.Count}; planned keys {string.Join(" ", keys.Select(k => k.text == "" ? "-" : k.text))}" +
               $"; plan [{string.Join(" ", Engine.Profile.PlanFor(u.Id, _plan))}]";
    }

    internal static void TestClose() { if (_visible) Show(false); }

    /// <summary>Test-only: close and open again, as the editor key does twice.</summary>
    internal static void TestReopen() { if (_visible) Show(false); Show(true); }

    /// <summary>Test-only: open the key capture popup (a key nothing uses), or cancel it.</summary>
    internal static void TestCapture(bool start)
    {
        if (start)
        {
            _testCaptured = null;
            StartCapture("Test key capture (changes nothing)", false, (c, _) => _testCaptured = c.ToLabel());
        }
        else CancelCapture();
    }

    /// <summary>The clicks of the slots shown ("Option|opt:upg_x", "Planned|plan:0"), for tests.</summary>
    private static readonly Dictionary<string, Action> _clicks = new();

    /// <summary>Test-only: click a shown slot as the mouse does. False when no such slot is shown.</summary>
    internal static bool TestClick(string id)
    {
        if (!_clicks.TryGetValue(id, out var click)) return false;
        click();
        return true;
    }

    /// <summary>Test-only: change a profile setting through the editor's own save path (as a click does).</summary>
    internal static void TestEdit(string field, string value) =>
        Edit(pp => typeof(Profile).GetProperty(field)?.SetValue(pp, value));

    /// <summary>Test-only: every text currently drawn in the editor (for the UI language checks).</summary>
    internal static string TestText()
    {
        if (_root == null || _root.WasCollected) return "";
        var all = _root.GetComponentsInChildren<TextMeshProUGUI>(true);
        return all == null ? "" : string.Join(" / ", all.Select(t => t == null ? "" : t.text ?? "").Where(s => s.Length > 0));
    }

    internal static string TestState() =>
        $"visible {_visible}, capture {(_capture != null ? _captureLabel : "none")}, captured {(_testCaptured ?? "none")}, tab {_tab}, unit {_unit} ({UnitCatalog.Get(_unit)?.Name}, role {UnitCatalog.Get(_unit)?.Role}), slot {_slot}, loca {(Loca.Ready ? "ready" : "not ready")}, card: " +
        string.Join(" | ", CardOfUnit().Select(e => $"{e.Slot} {e.OrderId} '{e.Name}' icon {e.Icon}/{e.Icon2}{(e.FromUpgrade ? " (upgrade)" : "")}")) +
        $" | upgrades: {string.Join(", ", UnitCatalog.Get(_unit)?.Upgrades.Select(u => $"{u.Id} max {u.Max} '{u.Name}'") ?? Array.Empty<string>())}" +
        $" | wargear grid: {TestGrid()}" +
        $" | panel: {PanelRowsText()}" +
        $" | options: {(UnitCatalog.Get(_unit) is { } ou ? string.Join(", ", WargearOptions(ou).Select(o => $"{o.up.Id}{(o.pre ? "(pre)" : "")} '{o.up.Name}'")) : "")}" +
        $" | no slot: {string.Join(", ", _noSlot.DefaultIfEmpty("none"))}" +
        $" | tooltips: {string.Join(" || ", _shownTips)}" +
        $" | list marks: {string.Join(", ", UnitCatalog.All().Where(x => x.Faction == "Necron").Select(x => (x, n: ConflictCount(x, Engine.Profile))).Where(t => t.n > 0).Select(t => $"{t.x.Id}!{t.n}"))}" +
        $" | list names: {string.Join(", ", UnitCatalog.All().Where(x => x.Faction.Contains("Marine") || string.IsNullOrWhiteSpace(x.Name) || x.Name == x.Id).Select(x => $"{x.Id}='{x.Name}'"))}" +
        $" | production: {string.Join(", ", UnitCatalog.Get(_unit)?.Production.Select(u => u.Ids != null ? $"{u.Name}[{string.Join("/", u.Ids)}]" : u.Id) ?? Array.Empty<string>())}" +
        $" | build menu: {string.Join(", ", UnitCatalog.Get(_unit)?.BuildMenu.Select(u => u.Id) ?? Array.Empty<string>())}" +
        $" | conflicts: {string.Join(" / ", _cardConflicts.Select(c => Plain(c.text)).DefaultIfEmpty("none"))}" +
        $" | global conflicts: {string.Join(" / ", _globalConflicts.Select(c => c.Line).DefaultIfEmpty("none"))}" +
        $" | build menus: {string.Join(", ", UnitCatalog.All().Select(u => u.Faction).Distinct().Select(f => $"{f}={UnitCatalog.FactionBuildMenu(f).Count}"))}" +
        $" | duplicate names: {string.Join(", ", UnitCatalog.All().GroupBy(u => (u.Faction, u.IsBuilding, u.Name)).Where(g => g.Count() > 1).Select(g => $"{g.Key.Name} ({string.Join(" ", g.Select(u => u.Id))})").DefaultIfEmpty("none"))}";

    private static string Plain(string rich) => System.Text.RegularExpressions.Regex.Replace(rich ?? "", "<[^>]+>", "");

    private static void BlockGameInput(bool block)
    {
        if (block)
        {
            var actions = InputSystem.ListEnabledActions();
            var maps = new HashSet<IntPtr>();
            foreach (var existing in _disabledMaps)
                if (existing != null && !existing.WasCollected) maps.Add(existing.Pointer);
            for (var i = 0; i < actions.Count; i++)
            {
                var m = actions[i]?.actionMap;
                if (m == null || m.WasCollected || string.Equals(m.name, "UI", StringComparison.OrdinalIgnoreCase) || !maps.Add(m.Pointer)) continue;
                _disabledMaps.Add(m);
            }
            foreach (var m in _disabledMaps)
                if (m != null && !m.WasCollected) try { m.Disable(); } catch { }
        }
        else
        {
            var inBattle = KingArt.BattleLib.Battle.Instance != null;
            foreach (var m in _disabledMaps)
            {
                if (m == null || m.WasCollected) continue;
                if (!inBattle && (m.name.StartsWith("InGame", StringComparison.OrdinalIgnoreCase) || string.Equals(m.name, "Gameplay", StringComparison.OrdinalIgnoreCase)))
                    continue;
                try { m.Enable(); } catch { }
            }
            _disabledMaps.Clear();
            Engine.ReapplyShadowing();
        }
    }

    // ---------- key capture ----------

    private static void StartCapture(string label, bool modifierOnly, Action<Chord, bool> done)
    {
        if (Time.frameCount == _captureClosedFrame) return;
        _capture = done; _captureModifier = modifierOnly; _captureLabel = label;
        _captureStartedFrame = Time.frameCount;
        Refresh();
    }

    /// <summary>The key capture: a popup over the dimmed editor, with Clear and Cancel (Backspace / Esc work too).</summary>
    private static void CapturePopup()
    {
        var dim = Box(_body, "CaptureDim", new Color(0, 0, 0, 0.6f));
        Place(dim, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        dim.GetComponent<Image>().raycastTarget = true; // clicks don't reach the page under it
        var pop = Box(dim, "CapturePopup", Panel);
        Place(pop, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-300, -120), new Vector2(300, 120));
        var frame = Box(pop, "Frame", Gold);
        Place(frame, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -3), Vector2.zero);
        var title = Label(pop, _captureLabel, 20, GoldLight, TextAlignmentOptions.Center);
        Place(title.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(20, -64), new Vector2(-20, -12));
        var hint = Label(pop, $"Press the {(_captureModifier ? "modifier, key or mouse button" : "key, mouse button or chord (with Ctrl / Shift / Alt)")} now.",
            16, Text, TextAlignmentOptions.Center);
        Place(hint.rectTransform, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(20, -22), new Vector2(-20, 22));
        var row = Row(pop, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-206, 18), new Vector2(206, 58));
        Button(row, "Clear  <size=12><color=#9AA3AD>Backspace</color></size>", ClearCapture, 200, 40, Panel2);
        Button(row, "Cancel  <size=12><color=#9AA3AD>Esc</color></size>", CancelCapture, 200, 40, Panel2);
    }

    private static readonly Key[] AllKeys = ((Key[])Enum.GetValues(typeof(Key)))
        .Where(k => k != Key.None && k != Key.IMESelected).ToArray();
    private static bool _refreshedInCapture;

    private static void CancelCapture() { _capture = null; _captureClosedFrame = Time.frameCount; Refresh(); }

    private static void ClearCapture()
    {
        var c0 = _capture; _capture = null; _captureClosedFrame = Time.frameCount;
        _refreshedInCapture = false;
        try { c0?.Invoke(default, _captureModifier); }
        catch (Exception e) { Plugin.L.LogError($"Editor capture: {e}"); }
        finally { if (!_refreshedInCapture) Refresh(); }
    }

    private static void Capture(Keyboard kb)
    {
        if (kb.escapeKey.wasPressedThisFrame) { CancelCapture(); return; }
        if (kb.backspaceKey.wasPressedThisFrame || kb.deleteKey.wasPressedThisFrame) { ClearCapture(); return; }
        // A left click that opened the capture popup is still the same frame's press; wait one frame so it is
        // not captured as Mouse 1.
        if (Time.frameCount > _captureStartedFrame)
            foreach (var mouse in AllMouseKeys)
            {
                if (mouse == MouseKey.Left || mouse == MouseKey.Right) continue;
                if (!InputKey.WasMousePressedThisFrame(mouse)) continue;
                var chord = _captureModifier ? new Chord(mouse)
                    : new Chord(mouse, kb.ctrlKey.isPressed, kb.shiftKey.isPressed, kb.altKey.isPressed);
                FinishCapture(chord);
                return;
            }
        foreach (var key in AllKeys)
        {
            UnityEngine.InputSystem.Controls.KeyControl ctl;
            try { ctl = kb[key]; } catch { continue; }
            if (ctl == null || !ctl.wasPressedThisFrame) continue;
            if (Chord.IsModifier(key) && !_captureModifier) continue; // wait for the real key
            var chord = _captureModifier ? new Chord(key)
                : new Chord(key, kb.ctrlKey.isPressed, kb.shiftKey.isPressed, kb.altKey.isPressed);
            FinishCapture(chord);
            return;
        }
    }

    private static void FinishCapture(Chord chord)
    {
        var c = _capture; _capture = null; _captureClosedFrame = Time.frameCount;
        _refreshedInCapture = false;
        try { c?.Invoke(chord, _captureModifier); }
        catch (Exception e) { Plugin.L.LogError($"Editor capture: {e}"); }
        finally { if (!_refreshedInCapture) Refresh(); }
    }

    private static string ModifierText(Chord c)
    {
        if (!c.Valid) return "";
        if (c.Key.IsMouse) return KeyNames.ProfileName(c.Key);
        return c.Key.KeyboardKey switch
        {
            Key.LeftCtrl or Key.RightCtrl => "Ctrl",
            Key.LeftShift or Key.RightShift => "Shift",
            Key.LeftAlt or Key.RightAlt => "Alt",
            _ => c.Key.KeyboardKey.ToString(),
        };
    }

    // ---------- profile editing ----------

    private static void Edit(Action<Profile> change)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var p = Engine.Profile.Clone();
        change(p);
        Prune(p);
        Engine.SaveAndApply(p);
        var applied = sw.ElapsedMilliseconds;
        _refreshedInCapture = true;
        Refresh();
        Plugin.Dbg($"Editor: change saved and applied in {applied} ms, window redrawn in {sw.ElapsedMilliseconds - applied} ms.");
    }

    private static AbilitySettings Settings(Profile p, string orderId, bool create)
    {
        var key = UnitCatalog.PlanKey(_unit);
        if (!p.Units.TryGetValue(key, out var u)) { if (!create) return null; p.Units[key] = u = new(); }
        if (!u.TryGetValue(orderId, out var s)) { if (!create) return null; u[orderId] = s = new(); }
        return s;
    }

    private static string MulticastName(SeveralUnitsMode m) => m switch
    {
        SeveralUnitsMode.All => "All units",
        SeveralUnitsMode.Closest => "Closest unit (to the target)",
        SeveralUnitsMode.Single => "One unit per press (in turn)",
        _ => "Game default",
    };

    private static bool Empty(AbilitySettings s) => s.Key == null && s.AutoCastByDefault == null && s.QuickCast == null && s.SeveralUnits == null && s.Shared == null;

    private static void Prune(Profile p)
    {
        foreach (var k in p.Abilities.Where(kv => kv.Value == null || Empty(kv.Value)).Select(kv => kv.Key).ToList()) p.Abilities.Remove(k);
        foreach (var (unit, dict) in p.Units.ToList())
        {
            foreach (var k in dict.Where(kv => kv.Value == null || Empty(kv.Value)).Select(kv => kv.Key).ToList()) dict.Remove(k);
            if (dict.Count == 0) p.Units.Remove(unit);
        }
        for (var n = 1; n <= 3; n++)
            foreach (var k in p.Plans(n).Where(kv => kv.Value == null || kv.Value.Count == 0).Select(kv => kv.Key).ToList()) p.Plans(n).Remove(k);
    }

    // ---------- window ----------

    private static void Build()
    {
        _font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f => f != null && !f.name.Contains("Fallback", StringComparison.OrdinalIgnoreCase))
                ?? Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault();
        _root = new GameObject("BetterHotkeysEditor");
        Object.DontDestroyOnLoad(_root);
        var canvas = _root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;
        var scaler = _root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;
        _root.AddComponent<GraphicRaycaster>();

        var win = Box(_root.transform, "Window", Bg);
        // The whole screen, less a margin; the scaler keeps the text size in step with the screen size.
        Place(win, Vector2.zero, Vector2.one, new Vector2(24, 24), new Vector2(-24, -24));
        var frameSprite = HudSprite("BUTTON_STANCES_FRAME");
        if (frameSprite != null)
        {
            var frame = Box(win, "Frame", Color.white, frameSprite);
            frame.GetComponent<Image>().raycastTarget = false;
            if (frameSprite.border != Vector4.zero) frame.GetComponent<Image>().fillCenter = false;
            Place(frame, Vector2.zero, Vector2.one, new Vector2(-4, -4), new Vector2(4, 4));
        }
        var title = Label(win, "Better Hotkeys", 26, GoldLight, TextAlignmentOptions.Left);
        Place(title.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(24, -52), new Vector2(-24, -12));
        var tabs = Row(win, new Vector2(0, 1), new Vector2(1, 1), new Vector2(300, -52), new Vector2(-200, -12));
        _tabButtons["global"] = Button(tabs, "Global", () => { _tab = "global"; Refresh(); }, 120);
        _tabButtons["units"] = Button(tabs, "Units", () => { _tab = "units"; Refresh(); }, 125);
        _tabButtons["buildings"] = Button(tabs, "Buildings", () => { _tab = "buildings"; Refresh(); }, 135);
        _tabButtons["keyboard"] = Button(tabs, "Keyboard", () => { _tab = "keyboard"; Refresh(); }, 135);
        var close = Button(win, "Close (Esc)", () => Show(false), 150);
        Place(close.GetComponent<RectTransform>(), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-174, -52), new Vector2(-24, -12));
        var body = new GameObject("Body", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        body.transform.SetParent(win, false);
        _body = body.GetComponent<RectTransform>();
        Place(_body, Vector2.zero, Vector2.one, new Vector2(16, 16), new Vector2(-16, -64));
    }

    private static void UpdateTabHighlights()
    {
        foreach (var kv in _tabButtons)
        {
            var active = string.Equals(kv.Key, _tab, StringComparison.OrdinalIgnoreCase);
            var btn = kv.Value;
            if (btn == null) continue;
            var img = btn.GetComponent<Image>();
            if (img != null) img.color = active ? Gold : Panel2;
            var lbl = btn.GetComponentInChildren<TextMeshProUGUI>();
            if (lbl != null) lbl.color = active ? Bg : Text;
        }
    }
    private static void Refresh()
    {
        UpdateTabHighlights();
        if (_body == null || _root == null || _root.WasCollected) return;
        _shownTips.Clear();
        _clicks.Clear();
        SaveScroll();
        _scrollViews.Clear();
        _actionChords.Clear();
        _gameKeyText.Clear();
        for (var i = _body.childCount - 1; i >= 0; i--) Object.Destroy(_body.GetChild(i).gameObject);
        try
        {
            if (_tab == "global") BuildGlobal();
            else if (_tab == "buildings") BuildBuildings();
            else if (_tab == "keyboard") BuildKeyboard();
            else BuildUnits();
            if (_capture != null) CapturePopup();
        }
        catch (Exception e) { Plugin.L.LogError($"Editor refresh: {e}"); }
    }

    // ---------- Units tab ----------

    private class Entry
    {
        public string Slot, OrderId, Icon, Icon2, Name;
        public bool IsAbility, CanAutoCast, FromUpgrade, Unbought;
        /// <summary>A pre-installed upgrade without an ability (a hero's weapon): the HUD keeps its slot but shows no
        /// key, and the slot's key does nothing for this unit.</summary>
        public bool Passive => (FromUpgrade && !IsAbility && Command == null) || (Command == null && UnitCatalog.IsPassive(OrderId));
        /// <summary>A game command of the stance column ("InGameCommands/AttachHero"): its key is a GameActionKeys entry.</summary>
        public string Command;
    }

    private static readonly HashSet<string> _openFactions = new(StringComparer.OrdinalIgnoreCase);
    private static bool _factionsSeeded;
    // Scroll positions of the window's lists, kept across redraws (each click redraws the window).
    private static readonly Dictionary<string, RectTransform> _scrollViews = new();
    private static readonly Dictionary<string, float> _scrollY = new();
    private static bool _openedBefore;

    /// <summary>Remember where every shown list is scrolled (restored when it is drawn again).</summary>
    private static void SaveScroll()
    {
        foreach (var (id, rt) in _scrollViews)
            try { if (rt != null && !rt.WasCollected && rt.gameObject != null) _scrollY[id] = rt.anchoredPosition.y; } catch { /* destroyed */ }
    }
    private static readonly Dictionary<string, string> _gameKeyText = new();

    /// <summary>The card of the shown unit, from the unit catalog (game data, or the exact card seen in battle).</summary>
    private static List<Entry> CardOfUnit() =>
        UnitCatalog.Get(_unit)?.Buttons.Select(b => new Entry
        {
            Slot = b.Slot, OrderId = b.OrderId, Icon = b.Icon, Icon2 = b.Icon2, Name = b.Name, IsAbility = b.IsAbility, CanAutoCast = b.CanAutoCast, FromUpgrade = b.FromUpgrade, Unbought = b.Unbought,
        }).OrderBy(e => e.Slot.StartsWith("Order_Slot") ? 0 : e.Slot.StartsWith("Wargear_Slot") ? 1 : 2)
          .ThenBy(e => SlotIndex(e.Slot)).ToList()
        ?? new List<Entry>();

    private static int SlotIndex(string slot) => slot != null && int.TryParse(slot.Substring(slot.LastIndexOf('_') + 1), out var n) ? n : 99;

    // The stance column and attach button of the HUD: game commands, the same for every unit.
    private static readonly (string name, string[] keywords, string[] icons)[] Commands =
    {
        ("Aggressive stance", new[] { "Aggressive" }, new[] { "Icon_Stance_Aggressive" }),
        ("Defensive stance", new[] { "Defensive" }, new[] { "Icon_Stance_Defensive" }),
        ("Hold position", new[] { "Stationary", "HoldPosition", "Hold" }, new[] { "Icon_Stance_Stationary" }),
        ("Melee / ranged", new[] { "CombatStyle", "MeleeRanged" }, new[] { "Icon_Order_Ranged" }),
        ("Attach to hero", new[] { "AttachHero" }, new[] { "Icon_Order_LinkHero" }),
    };

    /// <summary>The mod's own commands shown on the card (the stance keys): profile getter and setter.</summary>
    private static readonly Dictionary<string, (Func<Profile, string> get, Action<Profile, string> set)> ModCommands = new()
    {
        ["BetterHotkeys/StanceAggressive"] = (p => p.StanceAggressive, (p, v) => p.StanceAggressive = v),
        ["BetterHotkeys/StanceDefensive"] = (p => p.StanceDefensive, (p, v) => p.StanceDefensive = v),
        ["BetterHotkeys/StanceHold"] = (p => p.StanceHold, (p, v) => p.StanceHold = v),
    };
    private static readonly string[] StanceCommands = { "BetterHotkeys/StanceAggressive", "BetterHotkeys/StanceDefensive", "BetterHotkeys/StanceHold" };

    private static Entry CommandEntry(int i)
    {
        var (name, keywords, icons) = Commands[i];
        if (i < 3) return new Entry { Slot = "cmd:" + i, OrderId = StanceCommands[i], Name = name, Icon = icons[0], Command = StanceCommands[i] };
        var (path, _) = Bindings.CommandAnywhere(keywords);
        return new Entry { Slot = "cmd:" + i, OrderId = path ?? "(no game action)", Name = name, Icon = icons[0], Icon2 = icons.ElementAtOrDefault(1), Command = path ?? "" };
    }

    private static void BuildUnits()
    {
        var p = Engine.Profile;
        // Left: every unit and building of every faction, in collapsible faction sections, with the game's portraits.
                var units = UnitCatalog.All().Where(u => !u.IsBuilding).ToList();
        var left = Scroll(_body, new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0), new Vector2(300, 0), "units");
        if (units.Count == 0) Label(left, "The game's unit data isn't loaded yet.", 16, Dim, TextAlignmentOptions.Left, 30);
        else Label(left, "<color=#F2C26B>2 set</color>: keys you set on it  ·  <color=#E5484D>! 2</color>: key conflicts", 12, Dim, TextAlignmentOptions.Left, 20);
        var shown = UnitCatalog.Get(_unit);
        if (shown != null && !_factionsSeeded) { _factionsSeeded = true; _openFactions.Add(shown.Faction); }
        foreach (var group in units.GroupBy(u => u.Faction))
        {
            var faction = group.Key;
            var open = _openFactions.Contains(faction);
            var head = Button(left, $"{(open ? "-" : "+")}   {Pretty(faction).ToUpperInvariant()}   <color=#9AA3AD>{group.Count(u => !u.IsBuilding)}</color>", () =>
            {
                if (!_openFactions.Remove(faction)) _openFactions.Add(faction);
                Refresh();
            }, 280, 34, Panel);
            head.GetComponentInChildren<TextMeshProUGUI>().alignment = TextAlignmentOptions.Left;
            if (!open) continue;
            var bmId = BuildMenuPrefix + faction;
            var bm = UnitCatalog.FactionBuildMenu(faction);
            BuildMenuRow(left, bm.Count > 0 ? UnitCatalog.Get(bm[0].Id)?.Portrait ?? bm[0].Icon : null, _unit == bmId, () => { _unit = bmId; _slot = null; Refresh(); });
            var buildingsHeader = false;
            foreach (var unit in group)
            {
                if (unit.IsBuilding && !buildingsHeader)
                {
                    buildingsHeader = true;
                    Label(left, "   BUILDINGS", 13, Dim, TextAlignmentOptions.Left, 24);
                }
                var u = unit.Id;
                UnitRow(left, unit, u == shown?.Id, () => { _unit = u; _slot = null; Refresh(); });
            }
        }
        _badKeys.Clear();
        _cardConflicts.Clear();
        if (_unit != null && _unit.StartsWith(BuildMenuPrefix)) { FactionBuildMenuPage(_unit.Substring(BuildMenuPrefix.Length), p); return; }
        if (shown == null)
        {
            var hint = Label(_body, "Pick a unit or a building in the list (or select one in game) to edit its card.", 20, Dim, TextAlignmentOptions.Center);
            Place(hint.rectTransform, Vector2.zero, Vector2.one, new Vector2(320, 0), new Vector2(-InspW - 16, 0));
            return;
        }
        _unit = shown.Id;
        var entries = CardOfUnit();
        ComputeConflicts(shown, entries, p);

        // Centre: name, then the HUD card as the game lays it out, then the plan; all of it scrolls.
        var centre = ScrollPane(_body, new Vector2(0, 0), new Vector2(1, 1), new Vector2(316, 0), new Vector2(-InspW - 16, 0), "centre:" + shown.Id);
        // The top of the game's unit card: name bar, role and the game's bullet points, card art on the right.
        const float headH = 118;
        var uc = Box(centre, "UnitCard", new Color(0.06f, 0.06f, 0.06f, 1));
        Place(uc, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -headH), new Vector2(800 * S, 0));
        var art = Icon(shown.Portrait);
        if (art != null)
        {
            var ai = Box(uc, "Art", Color.white, art);
            ai.GetComponent<Image>().preserveAspect = true; ai.GetComponent<Image>().raycastTarget = false;
            Place(ai, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-116, 4), new Vector2(-4, 84));
        }
        var nameBar = Box(uc, "NameBar", new Color(0.14f, 0.14f, 0.14f, 1));
        Place(nameBar, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -32), Vector2.zero);
        var t = Label(nameBar, shown.Name, 22, new Color(0.91f, 0.88f, 0.81f, 1), TextAlignmentOptions.Left);
        Place(t.rectTransform, Vector2.zero, Vector2.one, new Vector2(12, 0), new Vector2(-12, 0));
        var bullets = string.IsNullOrEmpty(shown.Description) ? "" :
            System.Text.RegularExpressions.Regex.Replace(shown.Description, "</?indent[^>]*>", "");
        var info = Label(uc, $"<color=#E0BF63><size=17>{shown.Role ?? (shown.IsBuilding ? "Building" : Pretty(shown.Faction))}</size></color>\n{bullets}",
            13, new Color(0.9f, 0.89f, 0.85f, 1), TextAlignmentOptions.TopLeft);
        Place(info.rectTransform, Vector2.zero, Vector2.one, new Vector2(12, 4), new Vector2(-124, -36));

        // A building's card is its orders row; a unit's has the stances and the wargear row too.
        var cardH = shown.IsBuilding ? 140f : 470f;
        var card = Box(centre, "HudCard", Clear);
        Place(card, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -headH - 6 - cardH * S), new Vector2(800 * S, -headH - 6));
        BuildCard(card, shown, entries, p);

        // Under the card: the wargear menu (units) or the production and research panels (buildings).
        // Scrolls when it is taller than the room left (a hero's many wargear options).
        var planGo = new GameObject("Plan", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        planGo.transform.SetParent(centre, false);
        var plan = planGo.GetComponent<RectTransform>();
        plan.anchorMin = new Vector2(0, 1); plan.anchorMax = new Vector2(0, 1); plan.pivot = new Vector2(0, 1);
        plan.anchoredPosition = new Vector2(0, -headH - 6 - cardH * S - 12);
        plan.sizeDelta = new Vector2(800 * S, 0);
        if (shown.IsBuilding) BuildingPanels(plan, shown, p);
        else WargearPanel(plan, shown, p, 800); // a builder's build menu has its own page (Build menu, top of the faction)
        var planBottom = 0f;
        foreach (var r in plan.GetComponentsInChildren<RectTransform>())
            if (r != plan) planBottom = Math.Min(planBottom, plan.InverseTransformPoint(r.TransformPoint(new Vector3(r.rect.xMin, r.rect.yMin, 0))).y);
        plan.sizeDelta = new Vector2(800 * S, -planBottom);
        FitContent(centre);

        // Right: inspector.
        var right = Box(_body, "Inspector", Panel);
        Place(right, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-InspW, 0), Vector2.zero);
        Entry entry = _slot != null && _slot.StartsWith("cmd:") && int.TryParse(_slot.Substring(4), out var cmdIdx) && cmdIdx >= 0 && cmdIdx < Commands.Length
            ? CommandEntry(cmdIdx) : entries.FirstOrDefault(x => x.Slot == _slot);
        var col = Scroll(right, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, "inspector:" + _unit + "/" + _slot);
        _tipBox = null;
        _panelRows.Clear(); _panelBoxes.Clear();
        if (entry == null && _slot != null && _slot.Contains(':') && BuildSlotInspector(col, shown, p)) { SlotTooltip(col, shown, p); CloseTipBox(); return; }
        if (entry == null)
        {
            ConflictBox(col);
            Label(col, "Click a button of the card.", 18, Dim, TextAlignmentOptions.Left, 40);
            TooltipSection(col, "unit", shown.Id.Split('~')[0], shown.Name, false); // its text is on the card already
            return;
        }
        if (entry.Command != null) BuildCommandInspector(col, entry, p);
        else
        {
            BuildInspector(col, entry, p);
            TooltipSection(col, entry.OrderId != null && entry.OrderId.StartsWith("upg_") ? "upgrade" : "ability", entry.OrderId, entry.Name);
        }
        CloseTipBox();
    }

    private static void UnitRow(Transform parent, CatalogUnit unit, bool on, Action pick)
    {
        var b = Button(parent, "", pick, 280, 40, on ? GoldDark : Clear);
        var r = b.GetComponent<RectTransform>();
        var s = Icon(unit.Portrait);
        if (s == null && !string.IsNullOrEmpty(unit.Name))
        {
            var isPower = unit.Name.IndexOf("power", StringComparison.OrdinalIgnoreCase) >= 0;
            var isReq = unit.Name.IndexOf("requisition", StringComparison.OrdinalIgnoreCase) >= 0;
            if (isPower || isReq)
            {
                var tokens = isPower
                    ? new[] { "power", "energy", "generator", "resource" }
                    : new[] { "requisition", "req", "resource", "point", "capture" };
                try
                {
                    var pool = Resources.FindObjectsOfTypeAll<Sprite>();
                    foreach (var sp in pool)
                    {
                        if (sp == null || sp.WasCollected || string.IsNullOrEmpty(sp.name)) continue;
                        if (tokens.Any(t => sp.name.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            s = sp;
                            break;
                        }
                    }
                }
                catch { /* ignore lookup errors */ }
            }
        }
        if (s != null)
        {
            var img = Box(r, "Portrait", Color.white, s);
            img.GetComponent<Image>().preserveAspect = true;
            Place(img, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(6, -17), new Vector2(40, 17));
        }
        else if (!string.IsNullOrEmpty(unit.Name) &&
                 (unit.Name.IndexOf("power", StringComparison.OrdinalIgnoreCase) >= 0 ||
                  unit.Name.IndexOf("requisition", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            var tint = unit.Name.IndexOf("power", StringComparison.OrdinalIgnoreCase) >= 0
                ? new Color(0.25f, 0.65f, 1.0f, 0.9f)
                : new Color(0.95f, 0.72f, 0.20f, 0.9f);
            var badge = Box(r, "ResourceFallback", tint);
            Place(badge, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(10, -13), new Vector2(36, 13));
        }
        var l = Label(r, unit.Name, 15, on ? GoldLight : Text, TextAlignmentOptions.Left);
        Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(48, 0), new Vector2(-4, 0));
        var overrides = Engine.Profile.Units.TryGetValue(unit.Id, out var d) ? d.Count : 0;
        var conflicts = ConflictCount(unit, Engine.Profile);
        var chips = (overrides > 0 ? $"<color=#F2C26B>{overrides} set</color>" : "") +
                    (conflicts > 0 ? $"  <color=#E5484D><b>! {conflicts}</b></color>" : "");
        if (chips != "")
        {
            var chip = Label(r, chips.Trim(), 12, GoldLight, TextAlignmentOptions.Right);
            Place(chip.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 0), new Vector2(-8, 0));
            l.rectTransform.offsetMax = new Vector2(-(conflicts > 0 && overrides > 0 ? 80 : 44), 0);
        }
    }

    /// <summary>How many keys clash on this unit's card (what its page lists under Key conflicts).</summary>
    private static int ConflictCount(CatalogUnit unit, Profile p)
    {
        var shownUnit = _unit;
        var bad = _badKeys.ToList();
        var list = _cardConflicts.ToList();
        try
        {
            _unit = unit.Id;
            _badKeys.Clear(); _cardConflicts.Clear();
            ComputeConflicts(unit, CardOfUnit(), p);
            return _cardConflicts.Count;
        }
        catch { return 0; }
        finally
        {
            _unit = shownUnit;
            _badKeys.Clear(); foreach (var x in bad) _badKeys.Add(x);
            _cardConflicts.Clear(); _cardConflicts.AddRange(list);
        }
    }

    // ---------- the HUD card (InGameHud prefab "NewActionGrid": 800 x 470 at the game's reference size) ----------

    /// <summary>The inspector's width: what the window leaves beside the list and the card (420 at least).</summary>
    private static float InspW
    {
        get
        {
            // The canvas size under CanvasScaler (1920 x 1080 reference, width / height matched half and half).
            var w = Math.Max(1, Screen.width); var h = Math.Max(1, Screen.height);
            var scale = Mathf.Pow(2, Mathf.Lerp(Mathf.Log(w / 1920f, 2), Mathf.Log(h / 1080f, 2), 0.5f));
            var bodyW = w / scale - 48 - 32;
            return Math.Max(420, bodyW - 316 - 800 * S - 40);
        }
    }

    private const float S = 0.8f; // scale of the card (the game's own reference pixels x S)

    /// <summary>A rect in the game's card coordinates (x right, y down from the top-left), scaled.</summary>
    private static void At(RectTransform r, float x, float y, float w, float h) =>
        Place(r, new Vector2(0, 1), new Vector2(0, 1), new Vector2(x * S, -(y + h) * S), new Vector2((x + w) * S, -y * S));

    private static RectTransform HudBox(Transform parent, string name, string sprite, Color tint, float x, float y, float w, float h)
    {
        var s = sprite == null ? null : HudSprite(sprite);
        var r = Box(parent, name, s != null || sprite == null ? tint : new Color(0.1f, 0.1f, 0.11f, 0.95f), s);
        r.GetComponent<Image>().raycastTarget = false;
        At(r, x, y, w, h);
        return r;
    }

    private static void BuildCard(RectTransform card, CatalogUnit unit, List<Entry> entries, Profile p)
    {
        var grey = new Color(0.78f, 0.78f, 0.78f, 1);
        // Orders row (ActionGridContainer).
        HudBox(card, "ActionsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 0, 0, 670, 140);
        // The data grid in the orders row; abilities of pre-installed upgrades in the skills row, as in the HUD.
        var actionRow = entries.Where(e => !e.FromUpgrade).ToList();
        var granted = unit.IsBuilding ? new List<Entry>() : entries.Where(e => e.FromUpgrade).ToList();
        if (unit.IsBuilding) actionRow = entries;
        // The game puts the melee / ranged toggle in the orders row when the grid leaves room (its N button).
        if (!unit.IsBuilding && actionRow.Count < 5) actionRow.Add(CommandEntry(3));
        for (var i = 0; i < 5; i++)
        {
            if (i < actionRow.Count) HudButton(card, actionRow[i], p, 10 + 130 * i, 10, 120, 120);
            else HudBox(card, "Inset", "SM_HUD_INFO_SKILLS_INSET_FRAME", Color.white, 10 + 130 * i, 10, 120, 120);
        }

        if (!unit.IsBuilding)
        {
            // Stance column (StancesContainer, right): the three stances, the attach button at the bottom.
            HudBox(card, "StancesBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 670, 0, 130, 470);
            for (var i = 0; i < 3; i++) HudButton(card, CommandEntry(i), p, 680, 10 + 105 * i, 110, 100);
            HudButton(card, CommandEntry(4), p, 680, 340, 110, 120);
        }

        if (unit.IsBuilding) return;

        // Skills & upgrades (PRIMARY_UpgradeSlotsSection): title bar, then the slots.
        HudBox(card, "TitleBg", "SM_HUD_BOX_BACKGROUND_THIN", Color.white, 0, 140, 670, 50);
        HudBox(card, "TitleFrame", "SM_HUD_INFO_SKILLS_HEADER3", new Color(0.8f, 0.8f, 0.8f, 1), 0, 140, 670, 50);
        var title = Label(card, Loca.First(unit.IsBuilding ? "RESEARCH" : "WARGEAR", unit.IsBuilding ? "research_title" : "upgrade_grid_title").ToUpperInvariant(),
            26, HudGold, TextAlignmentOptions.Center);
        At(title.rectTransform, 60, 142, 550, 46);
        var u = Bindings.CommandAnywhere("ToggleUpgradeMenu");
        if (u.key.Valid) KeyBadge(card, u.key.ToShortString(), false, 12, 147, 40, 36);
        var plus = HudBox(card, "Plus", "Icon_UpgradeSlot_AddIcon_Small", HudGold, 622, 149, 34, 32);
        plus.GetComponent<Image>().preserveAspect = true;

        HudBox(card, "SlotsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", new Color(0.73f, 0.73f, 0.73f, 1), 0, 190, 670, 140);
        // Each slot as the game fills it: a planned upgrade in the slot that offers it, else the pre-installed
        // upgrade (its ability button when it grants one), else an empty slot.
        var (planned, planIdx, at) = WargearPlan(unit, p);
        var keys = PlannedAbilityKeys(unit, planned, p);
        var g = new Queue<Entry>(granted.Where(e => !e.Unbought));
        var visible = VisibleSlots(unit);
        for (var v = 0; v < 5; v++)
        {
            float x = 10 + 130 * v, y = 200;
            if (v >= visible.Count)
            {
                // Abilities of pre-installed upgrades the data doesn't tie to a slot, then empty insets.
                if (g.Count > 0) HudButton(card, g.Dequeue(), p, x, y, 120, 120);
                else HudBox(card, "Inset", "SM_HUD_INFO_SKILLS_INSET_FRAME", Color.white, x, y, 120, 120);
                continue;
            }
            var i = visible[v];
            var n = Array.IndexOf(at, i);
            if (n >= 0)
            {
                var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, planned[n], StringComparison.OrdinalIgnoreCase));
                var sel = "plan:" + planIdx[n];
                var (kt, km) = keys[n];
                HudSlot(card, "Planned", up?.Icon, kt, km, 0.5f, x, y, 120, 120, () => { _slot = sel; Refresh(); }, up?.Name ?? planned[n], null, sel);
                NumberTag(card, $"#{n + 1}", x + 4, y + 4);
                continue;
            }
            var pre = i < unit.SlotPre.Count ? unit.SlotPre[i] : null;
            if (pre != null && g.Count > 0) { HudButton(card, g.Dequeue(), p, x, y, 120, 120); continue; }
            if (pre != null && unit.Preinstalled.TryGetValue(pre, out var pu)) { HudSlot(card, "Installed", pu.Icon, null, false, 1f, x, y, 120, 120, null, pu.Name); continue; }
            HudBox(card, "Slot", "SM_HUD_BUTTON _SLOT", new Color(1, 1, 1, 0.55f), x, y, 120, 120);
            var add = HudBox(card, "Add", "Icon_UpgradeSlot_AddIcon_Small", new Color(0.37f, 0.36f, 0.36f, 1), x + 40, y + 40, 40, 40);
            add.GetComponent<Image>().preserveAspect = true;
        }
    }

    /// <summary>One command button (InGameHud UnitSkill prefab): slot background, icon, key badge bottom-right.</summary>
    private static void HudButton(RectTransform card, Entry e, Profile p, float x, float y, float w, float h)
    {
        var selected = e.Slot == _slot;
        var root = HudBox(card, e.Slot, "SM_HUD_BUTTON _SLOT", Color.white, x, y, w, h);
        var img = root.GetComponent<Image>();
        img.raycastTarget = true;
        var b = root.gameObject.AddComponent<Button>();
        var slot = e.Slot;
        b.onClick.AddListener((UnityAction)(() => { _slot = slot; Refresh(); }));
        var shade = Box(root, "Shading", new Color(0.80f, 0.76f, 0.76f, 1), HudSprite("MAINMENU_BUTTON_BG_FRAME"));
        shade.GetComponent<Image>().raycastTarget = false;
        if (shade.GetComponent<Image>().sprite == null) shade.GetComponent<Image>().color = Clear;
        Place(shade, Vector2.zero, Vector2.one, new Vector2(2, 2), new Vector2(-2, -2));
        var s = Icon(e.Icon, e.Icon2);
        var icon = Box(root, "Icon", s == null ? Clear : e.Unbought ? new Color(1, 1, 1, 0.4f) : Color.white, s);
        icon.GetComponent<Image>().raycastTarget = false;
        icon.GetComponent<Image>().preserveAspect = true;
        Place(icon, Vector2.zero, Vector2.one, new Vector2(8 * S, 8 * S), new Vector2(-8 * S, -8 * S));
        if (s == null)
        {
            var nl = Label(root, e.Name ?? e.OrderId, 13, Text, TextAlignmentOptions.Center);
            Place(nl.rectTransform, Vector2.zero, Vector2.one, new Vector2(6, 22), new Vector2(-6, -6));
        }
        var (key, tier) = e.Command != null ? CommandKey(e, p) : Resolve(p, e);
        // A weapon's slot: the game's HUD shows no key there (its key does nothing for this unit).
        if (!e.Passive)
        {
            var badge = KeyBadge(root, key.ToShortString(), e.Command != null ? p.GameActionKeys.ContainsKey(e.Command) || ModCommands.ContainsKey(e.Command) : tier < Tier.Slot, 0, 0, 0, 0,
                _badKeys.Contains(e.Slot));
            Place(badge, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-Math.Max(32, 14 + 13 * key.ToShortString().Length) * S, 0), new Vector2(0, 35 * S));
        }
        if (selected)
        {
            var f = Box(root, "Selected", Gold, HudSprite("Generic_MenuTab_Frame"));
            f.GetComponent<Image>().raycastTarget = false;
            if (f.GetComponent<Image>().sprite == null) { f.GetComponent<Image>().color = new Color(Gold.r, Gold.g, Gold.b, 0.35f); }
            Place(f, Vector2.zero, Vector2.one, new Vector2(-3, -3), new Vector2(3, 3));
        }
    }

    /// <summary>The HUD's key badge (ControlsInfo): dark box, grey outline, grey text; gold when the mod sets the key.</summary>
    private static RectTransform KeyBadge(Transform parent, string text, bool mine, float x, float y, float w, float h, bool bad = false)
    {
        var r = Box(parent, "Key", Color.white, HudSprite("SM_HUD_BOX_BACKGROUND"));
        if (r.GetComponent<Image>().sprite == null) r.GetComponent<Image>().color = new Color(0.07f, 0.08f, 0.10f, 0.96f);
        r.GetComponent<Image>().raycastTarget = false;
        if (w > 0) At(r, x, y, w, h);
        var frame = Box(r, "Outline", mine ? Gold : new Color(0.38f, 0.42f, 0.48f, 1), HudSprite("GenericUI_OutlineFrame"));
        frame.GetComponent<Image>().raycastTarget = false;
        if (bad) frame.GetComponent<Image>().color = Bad;
        if (frame.GetComponent<Image>().sprite == null) frame.GetComponent<Image>().color = bad ? Bad : Clear;
        Place(frame, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        var l = Label(r, text, 20, bad ? Bad : mine ? GoldLight : new Color(0.75f, 0.75f, 0.75f, 1), TextAlignmentOptions.Center);
        l.enableWordWrapping = false;
        Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(2, 0), new Vector2(-2, 0));
        return r;
    }

    // ---------- upgrade plan ----------

    /// <summary>For each planned upgrade: the key its ability will have. The game puts a bought upgrade's ability
    /// in the next free ability slot of the card, so it depends on the buying order, unless the ability has a key
    /// of its own (an ability override). Empty for an upgrade without an ability.</summary>
    private static List<(string text, bool mine)> PlannedAbilityKeys(CatalogUnit unit, List<string> plan, Profile p)
    {
        // From the data, not from a card seen in battle (that unit may have bought some already).
        var next = unit.FirstOptionSlot;
        var result = new List<(string, bool)>();
        foreach (var id in plan)
        {
            var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            var ab = up?.Abilities.FirstOrDefault();
            if (ab == null) { result.Add(("", false)); continue; }
            var slot = $"Order_Slot_{next}";
            next += up.Abilities.Count;
            if (UnitCatalog.IsPassive(ab.OrderId)) { result.Add(("", false)); continue; } // the game shows no key for it
            var (key, tier) = Resolve(p, new Entry { Slot = slot, OrderId = ab.OrderId });
            result.Add((key.Valid ? key.ToShortString() : "", tier < Tier.Slot));
        }
        return result;
    }

    /// <summary>For each plan item, the upgrade slot it goes in: the first free slot offering it (-1: none).</summary>
    private static int[] PlanSlots(CatalogUnit unit, List<string> plan)
    {
        var taken = new bool[unit.SlotOptions.Count];
        var result = new int[plan.Count];
        for (var k = 0; k < plan.Count; k++)
        {
            result[k] = -1;
            for (var i = 0; i < taken.Length; i++)
                if (!taken[i] && unit.SlotOptions[i].Contains(plan[k], StringComparer.OrdinalIgnoreCase)) { taken[i] = true; result[k] = i; break; }
        }
        return result;
    }

    /// <summary>The plan item (index into <paramref name="plan"/>) holding the slot that offers <paramref name="id"/>,
    /// when every slot offering it is taken by the plan (a unit gets one upgrade per slot); -1 when one is free.</summary>
    private static int SlotHolder(CatalogUnit unit, List<string> plan, int[] at, string id)
    {
        var holder = -1;
        for (var i = 0; i < unit.SlotOptions.Count; i++)
        {
            if (!unit.SlotOptions[i].Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            var n = Array.IndexOf(at, i);
            if (n < 0) return -1;
            if (holder < 0) holder = n;
        }
        return holder;
    }

    /// <summary>The wargear part of the plan (research left out): the items, their indexes in the whole plan,
    /// and the slot each goes in (-1: none left).</summary>
    private static (List<string> mine, List<int> idx, int[] at) WargearPlan(CatalogUnit unit, Profile p)
    {
        var plan = p.PlanFor(unit.Id, _plan);
        var idx = Enumerable.Range(0, plan.Count).Where(k => !UnitCatalog.IsResearch(plan[k])).ToList();
        var mine = idx.Select(k => plan[k]).ToList();
        return (mine, idx, PlanSlots(unit, mine));
    }

    /// <summary>The key a HUD slot shows for a game action ("Map/Action"): the mod's when the profile sets one.</summary>
    private static (string text, bool mine) ActionKey(Profile p, string path)
    {
        if (p.GameActionKeys.TryGetValue(path, out var v) && !string.IsNullOrWhiteSpace(v))
            return (v == GameActions.None ? "-" : Chord.Parse(v).ToShortString(), true);
        if (_gameKeyText.TryGetValue(path, out var t)) return (t, false);
        t = "";
        try
        {
            foreach (var asset in Bindings.InputAssets())
            {
                var a = asset?.FindAction(path, false);
                if (a == null) continue;
                var ch = Bindings.ReadChords(a);
                if (ch.Count > 0) { t = ch[0].ToShortString(); break; }
            }
        }
        catch (Exception e) { Plugin.Dbg($"Editor: key of {path}: {e.Message}"); }
        _gameKeyText[path] = t;
        return (t, false);
    }

    private static void CaptureActionKey(string label, string path) => StartCapture(label, false,
        (c, _) => Edit(pp => pp.GameActionKeys[path] = c.Valid ? c.ToProfileString() : GameActions.None)); // Clear: no key

    /// <summary>A HUD slot: frame, icon (or its name when there's no icon), key badge bottom-right; clickable when click is set.</summary>
    private static RectTransform HudSlot(RectTransform area, string name, string icon, string key, bool keyMine, float alpha,
        float x, float y, float w, float h, Action click, string text = null, string conflictId = null, string selectId = null)
    {
        var root = HudBox(area, name, "SM_HUD_BUTTON _SLOT", Color.white, x, y, w, h);
        if (click != null)
        {
            if ((selectId ?? conflictId) != null) _clicks[$"{name}|{selectId ?? conflictId}"] = click;
            root.GetComponent<Image>().raycastTarget = true;
            root.gameObject.AddComponent<Button>().onClick.AddListener((UnityAction)(() => click()));
        }
        var s = Icon(icon);
        var ic = Box(root, "Icon", s == null ? Clear : new Color(1, 1, 1, alpha), s);
        ic.GetComponent<Image>().raycastTarget = false;
        ic.GetComponent<Image>().preserveAspect = true;
        Place(ic, Vector2.zero, Vector2.one, new Vector2(8 * S, 8 * S), new Vector2(-8 * S, -8 * S));
        if (s == null && !string.IsNullOrEmpty(text))
        {
            var l = Label(root, text, 12, Text, TextAlignmentOptions.Center);
            l.raycastTarget = false;
            Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(4, 4), new Vector2(-4, -4));
        }
        if (!string.IsNullOrEmpty(key))
        {
            var b = KeyBadge(root, key, keyMine, 0, 0, 0, 0, conflictId != null && _badKeys.Contains(conflictId));
            Place(b, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-Math.Max(32, 14 + 13 * key.Length) * S, 0), new Vector2(0, 35 * S));
        }
        if ((selectId ?? conflictId) != null && _slot == (selectId ?? conflictId)) SelectedFrame(root);
        return root;
    }

    private static void SelectedFrame(RectTransform root)
    {
        var f = Box(root, "Selected", Gold, HudSprite("Generic_MenuTab_Frame"));
        f.GetComponent<Image>().raycastTarget = false;
        if (f.GetComponent<Image>().sprite == null) f.GetComponent<Image>().color = new Color(Gold.r, Gold.g, Gold.b, 0.35f);
        Place(f, Vector2.zero, Vector2.one, new Vector2(-3, -3), new Vector2(3, 3));
    }

    /// <summary>A small gold tag (plan position, count) at the top-left of a slot.</summary>
    private static void NumberTag(RectTransform area, string text, float x, float y, float w = 34)
    {
        var nb = HudBox(area, "Num", null, Gold, x, y, w, 24);
        var n = Label(nb, text, 18, Bg, TextAlignmentOptions.Center);
        n.enableWordWrapping = false; n.raycastTarget = false;
        Place(n.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
    }

    /// <summary>A HUD panel's title bar (key badge left, as on the wargear title), in card pixels.</summary>
    private static void PanelTitle(RectTransform area, string title, string key, bool mine, float x, float y, float w)
    {
        HudBox(area, "TitleBg", "SM_HUD_BOX_BACKGROUND_THIN", Color.white, x, y, w, 50);
        HudBox(area, "TitleFrame", "SM_HUD_INFO_SKILLS_HEADER3", new Color(0.8f, 0.8f, 0.8f, 1), x, y, w, 50);
        var t = Label(area, title, 24, HudGold, TextAlignmentOptions.Left);
        t.enableWordWrapping = false; t.raycastTarget = false;
        At(t.rectTransform, x + (string.IsNullOrEmpty(key) ? 18 : 64), y + 2, w - 220, 46);
        if (!string.IsNullOrEmpty(key)) KeyBadge(area, key, mine, x + 12, y + 7, 40, 36);
    }

    private static void PanelBg(RectTransform area, float x, float y, float w, float h) =>
        HudBox(area, "PanelBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", new Color(0.55f, 0.58f, 0.62f, 0.95f), x, y, w, h);

    private static void Note(RectTransform area, string text, float x, float y, float w, float h = 40)
    {
        var l = Label(area, text, 13, Dim, TextAlignmentOptions.TopLeft);
        l.raycastTarget = false;
        At(l.rectTransform, x, y, w, h);
    }

    private static string BuyKeyText(Profile p) =>
        string.IsNullOrEmpty(p.BuyKey(_plan)) ? "unbound: set it in the Global tab" : Chord.Parse(p.BuyKey(_plan)).ToLabel();

    /// <summary>The plan the editor shows and edits (1 to 3), each bought with its own key.</summary>
    private static int _plan = 1;

    /// <summary>"Plan 1 · 2 · 3" tabs from x (card pixels); a plan with items shows a dot. Returns where they end.</summary>
    private static float PlanTabs(RectTransform area, string unitId, Profile p, float x, float y)
    {
        for (var n = 1; n <= 3; n++)
        {
            var k = n;
            var has = p.PlanFor(unitId, n).Count > 0;
            var w = n == 1 ? 74 : 46;
            var b = Button(area, (n == 1 ? "Plan 1" : n.ToString()) + (has ? " •" : ""), () => { _plan = k; _slot = null; Refresh(); },
                w, 26, _plan == n ? Gold : Panel2);
            At(b.GetComponent<RectTransform>(), x, y, w / S, 26 / S);
            x += w / S + 5;
        }
        return x;
    }

    /// <summary>"X buys it", or where to set the key of the shown plan.</summary>
    private static string BuyHint(Profile p) =>
        string.IsNullOrEmpty(p.BuyKey(_plan)) ? $"plan {_plan} has no key yet (Global tab)" : $"{Chord.Parse(p.BuyKey(_plan)).ToLabel()} buys it";

    /// <summary>"Clear plan", right-aligned so that it ends at x (card pixels).</summary>
    private static void ClearPlanButton(RectTransform area, string unitId, Profile p, float right, float y)
    {
        if (p.PlanFor(unitId, _plan).Count == 0) return;
        var clr = Button(area, "Clear plan", () => Edit(pp => pp.Plans(_plan).Remove(UnitCatalog.PlanKey(unitId))), 100, 26);
        At(clr.GetComponent<RectTransform>(), right - 100 / S, y, 100 / S, 26 / S);
    }

    private static void AddToPlan(Profile pp, string unit, string id)
    {
        unit = UnitCatalog.PlanKey(unit);
        if (!pp.Plans(_plan).TryGetValue(unit, out var l) || l == null) pp.Plans(_plan)[unit] = l = new List<string>();
        l.Add(id);
    }

    /// <summary>The unit's wargear menu as the game shows it: what its slots offer (with the menu's keys), arrows,
    /// then the slots with the plan in them. Clicking an upgrade plans it, as many times as slots offer it.</summary>
    private static void WargearPanel(RectTransform area, CatalogUnit unit, Profile p, float W)
    {
        _noSlot = new List<string>();
        var plan = p.PlanFor(unit.Id, _plan);
        var mineIdx = Enumerable.Range(0, plan.Count).Where(k => !UnitCatalog.IsResearch(plan[k])).ToList();
        var mine = mineIdx.Select(k => plan[k]).ToList();
        var toggle = Bindings.CommandAnywhere("ToggleUpgradeMenu");
        PanelTitle(area, Loca.First("Wargear", "upgrade_grid_title").ToUpperInvariant(),
            toggle.key.Valid ? toggle.key.ToShortString() : null, false, 0, 0, W);

        var grid = WargearMenuGrid(unit);
        PlanTabs(area, unit.Id, p, W - 236, 12); // in the title bar: always in view
        var visible = VisibleSlots(unit);
        var rows = grid.Count == 0 ? 1 : grid.Max(g => g.row) + 1;
        PanelBg(area, 0, 50, W, 10 + 100 * rows);
        if (grid.Count == 0) Note(area, "This unit has no wargear.", 20, 90, W - 40);
        for (var i = 0; i < grid.Count; i++)
        {
            var (up, col, row) = grid[i];
            float x = 10 + 100 * col, y = 60 + 100 * row;
            var count = mine.Count(id => string.Equals(id, up.Id, StringComparison.OrdinalIgnoreCase));
            var full = count >= up.Max;
            var (k, km) = i < 10 ? ActionKey(p, $"InGameCommandsWargear/Wargear_Slot_{i}") : ("", false);
            // The same upgrade can be offered by several Wargear_Slot buttons: keep each button's own key
            // and selection, while the plan still stores the upgrade once per physical slot.
            var duplicate = grid.Count(g => string.Equals(g.up.Id, up.Id, StringComparison.OrdinalIgnoreCase)) > 1;
            var sel = "opt:" + up.Id + (duplicate ? "@" + i : "");
            // A click plans it (as many times as slots offer it) and shows it in the right panel.
            var oid = up.Id;
            HudSlot(area, "Option", up.Icon, k, km, full ? 0.4f : 1f, x, y, 90, 90,
                () => { _slot = sel; if (!full) Edit(pp => AddToPlan(pp, unit.Id, oid)); else Refresh(); }, up.Name, sel, sel);
            if (count > 0) NumberTag(area, $"{count}/{up.Max}", x + 4, y + 4, 46);
        }

        var oy = 60 + 100 * rows;
        var at = PlanSlots(unit, mine);
        if (visible.Count == 0) return;
        // The plan: a header line inside the panel (title left, Clear right), then the slot row as the game shows
        // it under the menu: an arrow over each slot that takes an upgrade.
        PanelBg(area, 0, oy, W, 170);
        var ph = Label(area, "UPGRADE PLAN", 16, HudGold, TextAlignmentOptions.Left);
        ph.enableWordWrapping = false; ph.raycastTarget = false;
        At(ph.rectTransform, 14, oy + 6, 200, 28);
        var hint = Label(area, $"Plan {_plan} · {BuyHint(p)}", 13, Dim, TextAlignmentOptions.Left);
        hint.enableWordWrapping = false; hint.raycastTarget = false;
        At(hint.rectTransform, 190, oy + 8, W - 190 - 150, 26);
        ClearPlanButton(area, unit.Id, p, W - 10, oy + 6);
        var keys = PlannedAbilityKeys(unit, mine, p);
        for (var v = 0; v < visible.Count; v++)
        {
            var i = visible[v];
            float x = 10 + 100 * v, y = oy + 72;
            if (unit.SlotOptions[i].Count > 0)
            {
                var arrow = HudBox(area, "Arrow", null, HudGold, x + 33, oy + 44, 24, 22);
                var arrowText = Label(arrow, "▼", 20, HudGold, TextAlignmentOptions.Center);
                arrow.GetComponent<Image>().color = Clear;
                Place(arrowText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            }
            var n = Array.IndexOf(at, i);
            if (n >= 0)
            {
                var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, mine[n], StringComparison.OrdinalIgnoreCase));
                var flat = mineIdx[n];
                var sel = "plan:" + flat;
                var (kt, kmine) = keys[n];
                // A click takes it out of the plan; the right panel still shows it (as an option).
                var pid = mine[n];
                HudSlot(area, "Planned", up?.Icon, kt, kmine, 0.6f, x, y, 90, 90,
                    () => { _slot = "opt:" + pid; Edit(pp => RemovePlanItem(pp, unit.Id, flat)); }, up?.Name ?? mine[n], null, sel);
                NumberTag(area, $"#{n + 1}", x + 4, y + 4);
            }
            else if (unit.SlotPre[i] != null && unit.Preinstalled.TryGetValue(unit.SlotPre[i], out var pu))
                HudSlot(area, "Installed", pu.Icon, null, false, 1f, x, y, 90, 90, null, pu.Name);
            else
            {
                HudBox(area, "Free", "SM_HUD_BUTTON _SLOT", new Color(1, 1, 1, 0.55f), x, y, 90, 90);
                var add = HudBox(area, "Add", "Icon_UpgradeSlot_AddIcon_Small", new Color(0.37f, 0.36f, 0.36f, 1), x + 27, y + 27, 36, 36);
                add.GetComponent<Image>().preserveAspect = true;
            }
        }
        // Planned upgrades no slot is left for (another planned upgrade holds the slot that offers them): shown after
        // the slots, framed red. The buy key skips them.
        var homeless = Enumerable.Range(0, mine.Count).Where(k => at[k] < 0).ToList();
        _noSlot = homeless.Select(k => mine[k]).ToList();
        for (var j = 0; j < homeless.Count; j++)
        {
            var n = homeless[j];
            float x = 10 + 100 * (visible.Count + j) + 20, y = oy + 72;
            if (x + 90 > W) break;
            var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, mine[n], StringComparison.OrdinalIgnoreCase));
            var sel = "plan:" + mineIdx[n];
            var hid = mine[n]; var hflat = mineIdx[n];
            HudSlot(area, "NoSlot", up?.Icon, "", false, 0.6f, x, y, 90, 90,
                () => { _slot = "opt:" + hid; Edit(pp => RemovePlanItem(pp, unit.Id, hflat)); }, up?.Name ?? mine[n], null, sel);
            var frame = Box(area, "NoSlotFrame", Bad, HudSprite("GenericUI_OutlineFrame"));
            frame.GetComponent<Image>().raycastTarget = false;
            if (frame.GetComponent<Image>().sprite == null) frame.GetComponent<Image>().color = new Color(Bad.r, Bad.g, Bad.b, 0.3f);
            At(frame, x - 2, y - 2, 94, 94);
            NumberTag(area, $"#{n + 1}", x + 4, y + 4);
            var why = Label(area, "no slot", 14, Bad, TextAlignmentOptions.Center);
            why.raycastTarget = false;
            At(why.rectTransform, x, oy + 44, 90, 24);
        }

        // An older plan with research in it: research now belongs on its building.
        if (plan.Any(UnitCatalog.IsResearch))
        {
            var mv = Button(area, "Research to buildings", () => Edit(pp => MoveResearchToBuildings(pp, unit)), 170, 26);
            At(mv.GetComponent<RectTransform>(), W - 10 - 100 / S - 16 - 170 / S, oy + 6, 170 / S, 26 / S);
        }
    }

    /// <summary>The upgrade slots the HUD shows, in order (an attach buff's slot is hidden).</summary>
    private static List<int> VisibleSlots(CatalogUnit unit) =>
        Enumerable.Range(0, unit.SlotOptions.Count).Where(i => i >= unit.SlotHidden.Count || !unit.SlotHidden[i]).ToList();

    /// <summary>The wargear menu as the game lays it out: one Wargear_Slot button per upgrade option of each game
    /// upgrade slot, in the game's order. A Double slot is one game upgrade slot shown in two HUD columns: its
    /// options are spread over those columns once. Three separate slots that offer the same options each get
    /// their own buttons. This is the order Wargear_Slot_0, 1... addresses, so it must not group equal slots.</summary>
    private static List<(CatalogUpgrade up, int col, int row)> WargearMenuGrid(CatalogUnit unit)
    {
        var grid = new List<(CatalogUpgrade up, int col, int row)>();
        var visible = VisibleSlots(unit);
        var columns = new Dictionary<int, int>();
        for (var v = 0; v < visible.Count; v++) columns[visible[v]] = v;
        CatalogUpgrade Find(string id) => unit.Upgrades.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        foreach (var group in unit.MenuGroups)
        {
            if (!columns.TryGetValue(group.FirstSlot, out var col0)) continue;
            var span = Math.Max(1, Math.Min(group.Span, visible.Count - col0));
            for (var n = 0; n < group.Options.Count; n++)
            {
                var up = Find(group.Options[n]);
                if (up == null) continue;
                grid.Add((up, span > 1 ? col0 + n % span : col0, span > 1 ? n / span : n));
            }
        }
        // Anything the game slots don't list (a variant's upgrade, a data anomaly): below, left to right.
        // These have no game key of their own; keep them visible in the plan.
        var extraRow = grid.Count == 0 ? 0 : grid.Max(g => g.row) + 1;
        var k = 0;
        foreach (var up in unit.Upgrades)
            if (!up.IsResearch && !grid.Any(g => string.Equals(g.up.Id, up.Id, StringComparison.OrdinalIgnoreCase)))
            { grid.Add((up, k % 5, extraRow + k / 5)); k++; }
        return grid;
    }

    /// <summary>The building upgrade menu: slots offering the same options share them, spread row by row over
    /// those slots' columns (column = the slot's place in the slot row). Buildings have no Wargear_Slot actions.</summary>
    private static List<(CatalogUpgrade up, int col, int row)> WargearGrid(CatalogUnit unit)
    {
        var grid = new List<(CatalogUpgrade up, int col, int row)>();
        var visible = VisibleSlots(unit);
        var done = new HashSet<int>();
        CatalogUpgrade Find(string id) => unit.Upgrades.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        for (var v = 0; v < visible.Count; v++)
        {
            var si = visible[v];
            if (done.Contains(si) || unit.SlotOptions[si].Count == 0) continue;
            var opts = unit.SlotOptions[si];
            var cols = Enumerable.Range(0, visible.Count).Where(c => !done.Contains(visible[c]) &&
                unit.SlotOptions[visible[c]].SequenceEqual(opts, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var c in cols) done.Add(visible[c]);
            var n = 0;
            foreach (var id in opts)
            {
                var up = Find(id);
                if (up == null || grid.Any(g => g.up.Id == up.Id)) continue;
                grid.Add((up, cols[n % cols.Count], n / cols.Count));
                n++;
            }
        }
        // Anything the slots don't list (shouldn't happen): below, left to right.
        var extraRow = grid.Count == 0 ? 0 : grid.Max(g => g.row) + 1;
        var k = 0;
        foreach (var up in unit.Upgrades)
            if (!up.IsResearch && !grid.Any(g => g.up.Id == up.Id)) { grid.Add((up, k % 5, extraRow + k / 5)); k++; }
        return grid;
    }

    /// <summary>The menu's options in key order: the unit menu (see WargearMenuGrid) or a building's places
    /// (see WargearGrid).</summary>
    private static List<(CatalogUpgrade up, bool pre)> WargearOptions(CatalogUnit unit)
    {
        var list = (unit.IsBuilding ? WargearGrid(unit) : WargearMenuGrid(unit)).Select(g => (g.up, false)).ToList();
        if (unit == null || !unit.IsBuilding || string.IsNullOrEmpty(unit.Name)) return list;
        var isResNode = unit.Name.IndexOf("Power Node", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        unit.Name.IndexOf("Requisition Point", StringComparison.OrdinalIgnoreCase) >= 0;
        if (!isResNode || string.IsNullOrWhiteSpace(unit.Faction)) return list;

        var fNorm = unit.Faction.Replace("_", "").Replace(" ", "").ToLowerInvariant();
        var code = fNorm.Contains("mechanicus") || fNorm.Contains("admech") ? "_adm_"
                 : fNorm.Contains("necron") ? "_nec_"
                 : fNorm.Contains("ork") ? "_ork_"
                 : fNorm.Contains("marine") ? "_sm_"
                 : fNorm.Contains("guard") || fNorm.Contains("astra") ? "_ig_"
                 : "";
        if (string.IsNullOrEmpty(code)) return list;

        var factionMatched = list.Where(o =>
            (!string.IsNullOrEmpty(o.up?.Id) && o.up.Id.IndexOf(code, StringComparison.OrdinalIgnoreCase) >= 0) ||
            (!string.IsNullOrEmpty(o.up?.Building) && o.up.Building.IndexOf(code, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        return factionMatched.Count > 0 ? factionMatched : list;
    }

    private static void MoveResearchToBuildings(Profile pp, CatalogUnit unit)
    {
        var flat = pp.PlanFor(unit.Id, _plan);
        foreach (var r in flat.Where(UnitCatalog.IsResearch).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var b = UnitCatalog.All().FirstOrDefault(x => x.IsBuilding && x.Faction == unit.Faction &&
                                                         x.Upgrades.Any(u => string.Equals(u.Id, r, StringComparison.OrdinalIgnoreCase)));
            if (b != null && !pp.PlanFor(b.Id, _plan).Contains(r, StringComparer.OrdinalIgnoreCase)) AddToPlan(pp, b.Id, r);
        }
        pp.Plans(_plan)[UnitCatalog.PlanKey(unit.Id)] = flat.Where(x => !UnitCatalog.IsResearch(x)).ToList();
    }

    /// <summary>A building's Production and Research panels as the game shows them, with their keys. Production
    /// slots set the game's production keys; research is clicked into the building's plan.</summary>
    /// <summary>A building's upgrade places, in order. Tiers of one upgrade (Sensorium I, II, III; Tomb Citadel II, III,
    /// IV) are one place: the game shows the next one in the same spot once the previous one is done, so they can't be
    /// planned. Upgrades that only share a name (three Power Generators) are separate places.</summary>
    private static List<List<CatalogUpgrade>> UpgradePlaces(CatalogUnit unit)
    {
        var ups = WargearOptions(unit).Where(o => !o.pre).Select(o => o.up).ToList();
        var places = new List<List<CatalogUpgrade>>();
        foreach (var up in ups)
        {
            var stem = UnitCatalog.StripTierNumeral(up.Name);
            // Same name but for the tier numeral, and the first of the chain has one too.
            var chain = stem == up.Name ? null : places.FirstOrDefault(pl =>
                UnitCatalog.StripTierNumeral(pl[0].Name) == stem && pl[0].Name != stem && pl.All(x => x.Name != up.Name));
            if (chain != null) chain.Add(up); else places.Add(new List<CatalogUpgrade> { up });
        }
        return places;
    }

    private static string ChainName(List<CatalogUpgrade> place) => place.Count == 0 ? "" : UnitCatalog.StripTierNumeral(place[0].Name);

    private static void BuildingPanels(RectTransform area, CatalogUnit unit, Profile p)
    {
        const float W = 570;
        float y = 0;
        // A building's own upgrades (Power generators...): planned like a unit's; a chain of tiers is one place, not planned.
        var places = UpgradePlaces(unit);
        if (places.Count > 0)
        {
            var uplan = p.PlanFor(unit.Id, _plan);
            PanelTitle(area, Loca.First("Upgrades", "upgrades_title", "hud_upgrades_title").ToUpperInvariant(), null, false, 0, y, W);
            var urows = (places.Count + 4) / 5;
            PanelBg(area, 0, y + 50, W, 10 + 110 * urows);
            for (var i = 0; i < places.Count; i++)
            {
                var up = places[i][0];
                var chain = places[i].Count > 1;
                var isResourceNode = !string.IsNullOrEmpty(unit?.Name) &&
                    (unit.Name.IndexOf("Power Node", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     unit.Name.IndexOf("Requisition Point", StringComparison.OrdinalIgnoreCase) >= 0);
                var (k, km) = (!isResourceNode && i < 4)
                    ? ActionKey(p, $"InGameStructureCommands/Structure_Skill_{i}")
                    : ("", false);
                var own = UnitKey(p, unit.Id, up.Id);
                if (own.Valid) (k, km) = (own.ToShortString(), true);
                float x = 10 + 110 * (i % 5), uy = y + 60 + 110 * (i / 5);
                var sel = "opt:" + up.Id;
                if (chain)
                {
                    HudSlot(area, "Upgrade", up.Icon, k, km, 1f, x, uy, 100, 100, () => { _slot = sel; Refresh(); }, ChainName(places[i]), null, sel);
                    // tier badge hidden
                    continue;
                }
                // Each upgrade slot uses its own keybinding rather than queueing plan order badges.
                HudSlot(area, "Upgrade", up.Icon, k, km, 1f, x, uy, 100, 100,
                    () => { _slot = sel; Refresh(); }, up.Name, null, sel);
            }
            y += 50 + 10 + 110 * urows + 16;
        }
        if (unit.Production.Count > 0)
        {
            PanelTitle(area, Loca.First("Production", "production_title", "hud_production_title"), null, false, 0, y, W);
            var count = Math.Min(15, unit.Production.Count);
            var rows = (count + 4) / 5;
            PanelBg(area, 0, y + 50, W, 10 + 110 * rows);
            for (var i = 0; i < count; i++)
            {
                var pu = unit.Production[i];
                var cu = UnitCatalog.Get(pu.Id);
                var (k, km) = ProdKey(p, unit, i);
                var n = i + 1;
                var sel = "prod:" + i;
                HudSlot(area, "Unit", cu?.Portrait, k, km, 1f, 10 + 110 * (i % 5), y + 60 + 110 * (i / 5), 100, 100,
                    () => { _slot = sel; Refresh(); }, pu.Ids != null ? pu.Name : cu?.Name ?? pu.Name, sel);
            }
            y += 50 + 10 + 110 * rows + 16;
        }

        var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
        if (research.Count == 0) return;
        var plan = p.PlanFor(unit.Id, _plan);
        PanelTitle(area, Loca.First("Research", "research_title"), null, false, 0, y, W);
        var rrows = (Math.Min(10, research.Count) + 4) / 5;
        PanelBg(area, 0, y + 50, W, 10 + 110 * rrows);
        for (var i = 0; i < research.Count && i < 10; i++)
        {
            var r = research[i];
            var at = plan.FindIndex(x => string.Equals(x, r.Id, StringComparison.OrdinalIgnoreCase));
            var (k, km) = i < 5 ? ActionKey(p, $"InGameStructureCommands/Structure_Research_{i}") : ("", false);
            float x = 10 + 110 * (i % 5), ry = y + 60 + 110 * (i / 5);
            var sel = "res:" + i;
            var rid = r.Id;
            HudSlot(area, "Research", r.Icon, k, km, at >= 0 ? 1f : 0.75f, x, ry, 100, 100,
                () => { _slot = sel; if (_editingResearchPlan) Edit(pp => { if (at >= 0) RemovePlanItem(pp, unit.Id, at); else AddToPlan(pp, unit.Id, rid); }); else Refresh(); }, r.Name, sel);
            if (at >= 0) NumberTag(area, $"#{at + 1}", x + 4, ry + 4);
        }
        y += 50 + 10 + 110 * rrows + 8;
        PlanTabs(area, unit.Id, p, 0, y);
        ClearPlanButton(area, unit.Id, p, W, y);
        var planToggle = Button(area, _editingResearchPlan ? "Done planning" : "Edit plan",
            () => { _editingResearchPlan = !_editingResearchPlan; Refresh(); }, 110, 26);
        At(planToggle.GetComponent<RectTransform>(), W - 220 / S, y, 110 / S, 26 / S);
        Note(area, $"Click a research to see it and plan it (#n = order) in the plan shown. Its key " +
                   $"({BuyKeyText(p)}) starts the plan while the building is selected.", 0, y + 36, W, 60);
    }

    /// <summary>A builder's build menu: the structures in the game's order, with the build menu keys.</summary>
    private static void BuildMenuPanel(RectTransform area, CatalogUnit unit, Profile p, float x0, float W)
    {
        // The game's grid: five columns, two rows (the ten slot keys); empty cells shown, as in game.
        const int perRow = 5;
        const float cell = 112;
        PanelTitle(area, Loca.First("Build Menu", "build_menu_title", "hud_build_menu_title"), null, false, x0, 0, 10 + cell * perRow);
        var count = Math.Min(15, unit.BuildMenu.Count);
        var rows = Math.Max(2, (count + perRow - 1) / perRow);
        PanelBg(area, x0, 50, 10 + cell * perRow, 10 + cell * rows);
        for (var i = 0; i < perRow * rows; i++)
        {
            float x = x0 + 10 + cell * (i % perRow), y = 60 + cell * (i / perRow);
            if (i >= count) { HudBox(area, "Empty", "SM_HUD_INFO_SKILLS_INSET_FRAME", Color.white, x, y, cell - 10, cell - 10); continue; }
            var b = unit.BuildMenu[i];
            var cb = UnitCatalog.Get(b.Id);
            var own = MenuKey(p, unit.Faction, b.Id);
            var (k, km) = own.Valid ? (own.ToShortString(), true) : i < 10 ? ActionKey(p, $"InGameCommandsBuilding/Building_Slot_{i}") : ("", false);
            var sel = "build:" + i;
            HudSlot(area, "Structure", cb?.Portrait ?? b.Icon, k, km, 1f, x, y, cell - 10, cell - 10,
                () => { _slot = sel; Refresh(); }, cb?.Name ?? b.Name, sel);
        }
    }

    private const string BuildMenuPrefix = "buildmenu:";

    private static void BuildMenuRow(Transform parent, string portrait, bool on, Action pick)
    {
        var b = Button(parent, "", pick, 280, 40, on ? GoldDark : Clear);
        var r = b.GetComponent<RectTransform>();
        var s = Icon(portrait);
        if (s != null)
        {
            var img = Box(r, "Portrait", Color.white, s);
            img.GetComponent<Image>().preserveAspect = true;
            Place(img, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(6, -17), new Vector2(40, 17));
        }
        var l = Label(r, Loca.First("Build Menu", "build_menu_title", "hud_build_menu_title"), 15, on ? GoldLight : Text, TextAlignmentOptions.Left);
        Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(48, 0), new Vector2(-4, 0));
    }

    /// <summary>A faction's build menu on its own page (not every faction has a builder unit).</summary>
    private static void FactionBuildMenuPage(string faction, Profile p)
    {
        var centre = Box(_body, "Centre", Clear);
        Place(centre, new Vector2(0, 0), new Vector2(0, 1), new Vector2(316, 0), new Vector2(316 + 800 * S, 0));
        var t = Label(centre, $"{Pretty(faction)}: {Loca.First("Build Menu", "build_menu_title", "hud_build_menu_title")}", 22, Text, TextAlignmentOptions.Left);
        Place(t.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -36), Vector2.zero);
        var area = Box(centre, "BuildMenu", Clear);
        Place(area, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(0, -44));
        var menu = new CatalogUnit { Id = BuildMenuPrefix + faction, Faction = faction, BuildMenu = UnitCatalog.FactionBuildMenu(faction) };
        if (menu.BuildMenu.Count == 0)
        {
            Note(area, "The game data has no build menu for this faction. Its keys are the same as every faction's:", 0, 0, 800, 30);
            menu.BuildMenu = Enumerable.Range(0, 10).Select(i => new CatalogUpgrade { Id = $"slot{i}", Name = $"Slot {i + 1}" }).ToList();
            var shifted = Box(area, "Slots", Clear);
            Place(shifted, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(0, -32));
            ComputeBuildMenuConflicts(menu.BuildMenu, p);
            BuildMenuPanel(shifted, menu, p, 0, 800);
        }
        else
        {
            ComputeBuildMenuConflicts(menu.BuildMenu, p);
            BuildMenuPanel(area, menu, p, 0, 800);
        }
        var right = Box(_body, "Inspector", Panel);
        Place(right, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-InspW, 0), Vector2.zero);
        var col = Scroll(right, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, "inspector:" + _unit + "/" + _slot);
        _tipBox = null;
        _panelRows.Clear(); _panelBoxes.Clear();
        if (_slot == null || !BuildSlotInspector(col, menu, p)) { ConflictBox(col); Label(col, "Click a slot of the build menu.", 18, Dim, TextAlignmentOptions.Left, 40); }
        else { SlotTooltip(col, menu, p); CloseTipBox(); }
    }

    // ---------- key conflicts on the shown card ----------

    private static readonly HashSet<string> _badKeys = new();
    private static readonly List<(string text, string id)> _cardConflicts = new();

    /// <summary>The key of a game action ("Map/Action"): the mod's when the profile sets one, else the game's.</summary>
    private static readonly Dictionary<string, Chord> _actionChords = new();

    private static Chord ActionChord(Profile p, string path)
    {
        if (p.GameActionKeys.TryGetValue(path, out var v) && !string.IsNullOrWhiteSpace(v))
            return v == GameActions.None ? default : Chord.Parse(v);
        if (_actionChords.TryGetValue(path, out var cached)) return cached;
        var found = GameActionChord(path);
        _actionChords[path] = found;
        return found;
    }

    private static Chord GameActionChord(string path)
    {
        try
        {
            foreach (var asset in Bindings.InputAssets())
            {
                var a = asset?.FindAction(path, false);
                if (a == null) continue;
                var ch = Bindings.ReadChords(a);
                if (ch.Count > 0) return ch[0];
            }
        }
        catch { /* none */ }
        return default;
    }

    /// <summary>Which keys of the shown card are used twice in the same input map, or also by a global hotkey
    /// (the game's or the mod's). InGameCommands and InGameCommandsWargear are separate maps: a shared key
    /// there is not a conflict.</summary>
    private static void ComputeConflicts(CatalogUnit unit, List<Entry> entries, Profile p)
    {
        var items = new List<(string id, string name, Chord key, string where, string map)>();
        foreach (var e in entries.Where(x => !x.Passive))
            items.Add((e.Slot, e.Name ?? e.OrderId, Resolve(p, e).key, null, "InGameCommands"));
        if (!unit.IsBuilding)
        {
            for (var i = 0; i < Commands.Length; i++)
            {
                var c = CommandEntry(i);
                items.Add((c.Slot, c.Name, CommandKey(c, p).Item1, null, "InGameCommands"));
            }
            var grid = WargearMenuGrid(unit);
            var counts = grid.GroupBy(g => g.up.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Math.Min(10, grid.Count); i++)
            {
                var up = grid[i].up;
                var id = "opt:" + up.Id + (counts[up.Id] > 1 ? "@" + i : "");
                items.Add((id, up.Name, ActionChord(p, $"InGameCommandsWargear/Wargear_Slot_{i}"), "wargear menu", "InGameCommandsWargear"));
            }
        }
        if (unit.IsBuilding)
        {
            for (var i = 0; i < Math.Min(10, unit.Production.Count); i++)
            {
                var own = ProdOverride(p, unit.Id, unit.Production[i]);
                items.Add(("prod:" + i, unit.Production[i].Ids != null ? unit.Production[i].Name : UnitCatalog.Get(unit.Production[i].Id)?.Name ?? unit.Production[i].Name,
                    own.Valid ? own : ActionChord(p, $"InGameStructureCommands/Structure_Slot_{i}"), "production", "InGameStructureCommands"));
            }
            var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
            for (var i = 0; i < Math.Min(5, research.Count); i++)
                items.Add(("res:" + i, research[i].Name, ActionChord(p, $"InGameStructureCommands/Structure_Research_{i}"), "research", "InGameStructureCommands"));
        }
        // A builder's build menu keys work while its card is up (build menu open): they clash with the card's.
        if (unit.BuildMenu.Count > 0)
            for (var i = 0; i < Math.Min(10, unit.BuildMenu.Count); i++)
            {
                var own = MenuKey(p, unit.Faction, unit.BuildMenu[i].Id);
                items.Add(("build:" + i, UnitCatalog.Get(unit.BuildMenu[i].Id)?.Name ?? unit.BuildMenu[i].Name,
                    own.Valid ? own : ActionChord(p, $"InGameCommandsBuilding/Building_Slot_{i}"), "build menu", "InGameCommandsBuilding"));
            }
        Report(items, p);
    }

    /// <summary>The key of one item of a faction's build menu (stored as a unit override of "buildmenu:Faction").</summary>
    private static Chord MenuKey(Profile p, string faction, string structure) => UnitKey(p, BuildMenuKeys.Prefix + faction, structure);

    private static void ComputeBuildMenuConflicts(List<CatalogUpgrade> menu, Profile p)
    {
        var items = new List<(string id, string name, Chord key, string where, string map)>();
        for (var i = 0; i < Math.Min(10, menu.Count); i++)
        {
            var own = MenuKey(p, UnitCatalog.Get(menu[i].Id)?.Faction ?? "", menu[i].Id);
            items.Add(("build:" + i, UnitCatalog.Get(menu[i].Id)?.Name ?? menu[i].Name, own.Valid ? own : ActionChord(p, $"InGameCommandsBuilding/Building_Slot_{i}"), null, "InGameCommandsBuilding"));
        }
        Report(items, p);
    }

    private static void Report(List<(string id, string name, Chord key, string where, string map)> items, Profile p)
    {
        foreach (var g in items.Where(x => x.key.Valid).GroupBy(x => (x.map, x.key)))
        {
            var key = g.Key.key;
            var names = g.Select(x => x.where == null ? x.name : $"{x.name} ({x.where})").ToList();
            var globals = new List<string>();
            if (Bindings.GlobalByChord.TryGetValue(key, out var gl)) globals.AddRange(gl.Select(n => n.Substring(n.IndexOf('/') + 1)));
            // A stance button of the card is the mod's stance hotkey itself: not a clash with itself.
            var self = g.Where(x => x.id.StartsWith("cmd:") && int.TryParse(x.id.Substring(4), out var ci) && ci < StanceCommands.Length)
                        .Select(x => StanceCommands[int.Parse(x.id.Substring(4))]).ToHashSet();
            globals.AddRange(GlobalHotkeys.On(key).Where(n => !self.Contains(n)).Select(GlobalHotkeys.Label));
            if (names.Count < 2 && globals.Count == 0) continue;
            foreach (var x in g) _badKeys.Add(x.id);
            _cardConflicts.Add(($"<color=#E5484D><b>{key.ToLabel()}</b></color>   {string.Join("  ·  ", names.Concat(globals))}", g.First().id));
        }
    }

    private static void ConflictBox(Transform col)
    {
        if (_cardConflicts.Count == 0) return;
        Label(col, $"Key conflicts ({_cardConflicts.Count}): only one of each works", 16, Bad, TextAlignmentOptions.Left, 26);
        foreach (var (text, id) in _cardConflicts.Take(8))
        {
            var b = Button(col, text, () => { _slot = id; Refresh(); }, 396, 30, _slot == id ? GoldDark : Panel2);
            var l = b.GetComponentInChildren<TextMeshProUGUI>();
            l.alignment = TextAlignmentOptions.Left; l.fontSize = 14;
        }
    }

    /// <summary>Remove the n-th item of the expanded plan ("upg*3" counts three).</summary>
    private static void RemovePlanItem(Profile p, string unit, int n)
    {
        unit = UnitCatalog.PlanKey(unit);
        if (!p.Plans(_plan).TryGetValue(unit, out var l) || l == null) return;
        var flat = p.PlanFor(unit, _plan);
        if (n < 0 || n >= flat.Count) return;
        flat.RemoveAt(n);
        p.Plans(_plan)[unit] = flat;
    }

    /// <summary>"AdeptusMechanicus" -> "Adeptus Mechanicus".</summary>
    private static string Pretty(string faction) =>
        System.Text.RegularExpressions.Regex.Replace(faction ?? "", "(?<=[a-z])([A-Z])", " $1");

    private static (Chord key, Tier tier) Resolve(Profile p, Entry e)
    {
        var (text, tier) = p.ExplicitKey(_unit, e.OrderId);
        if (text != null) return (Chord.Parse(text), tier);
        if (e.Slot.StartsWith("Structure_")) return (ActionChord(p, StructurePath(e.Slot)), Tier.Slot); // the Structure Hotkeys
        if (p.GenericUnitLayout.TryGetValue(e.Slot, out var g) && !string.IsNullOrWhiteSpace(g)) return (Chord.Parse(g), Tier.Slot);
        return (GameKey(e), Tier.Slot);
    }

    private static (Chord, Tier) CommandKey(Entry e, Profile p)
    {
        if (e.Command != null && ModCommands.TryGetValue(e.Command, out var mc)) return (Chord.Parse(mc.get(p)), Tier.Slot);
        if (!string.IsNullOrEmpty(e.Command) && p.GameActionKeys.TryGetValue(e.Command, out var k) && !string.IsNullOrWhiteSpace(k)) return (Chord.Parse(k), Tier.Slot);
        var (_, game) = Bindings.CommandAnywhere(e.Command?.Substring(e.Command.IndexOf('/') + 1) ?? "-");
        return (game, Tier.Slot);
    }

    private static Chord GameKey(Entry e) => Bindings.SlotChordAnywhere(e.Slot);

    private static string StructurePath(string slot) => "InGameStructureCommands/" + slot;

    /// <summary>A building slot's name by its place: "Order slot 2" for Structure_Order_Slot_1.</summary>
    private static string StructureSlotName(string slot)
    {
        var us = slot.LastIndexOf('_');
        if (us < 0 || !int.TryParse(slot.Substring(us + 1), out var i)) return slot;
        var family = slot.Substring(0, us) switch
        {
            "Structure_Order_Slot" => "Order slot",
            "Structure_Skill" => "Upgrade place",
            "Structure_Research" => "Research slot",
            "Structure_Slot" => "Slot",
            _ => null,
        };
        return family == null ? slot : $"{family} {i + 1}";
    }

    // ---------- inspector ----------

    private static void InspectorHead(Transform col, Entry e, string where)
    {
        var head = Row(col, 64);
        _panelRows.Add(("Title", head.GetComponent<RectTransform>(), true));
        var cell = Box(head, "Icon", Color.white, HudSprite("SM_HUD_BUTTON _SLOT"));
        var cle = cell.gameObject.AddComponent<LayoutElement>(); cle.preferredWidth = 60; cle.preferredHeight = 60;
        var s = Icon(e.Icon, e.Icon2);
        if (s != null)
        {
            var ic = Box(cell, "I", Color.white, s);
            ic.GetComponent<Image>().preserveAspect = true;
            Place(ic, Vector2.zero, Vector2.one, new Vector2(5, 5), new Vector2(-5, -5));
        }
        Label(head, $"<size=12><color=#9AA3AD>{where}</color></size>\n{e.Name ?? e.OrderId}", 22, GoldLight, TextAlignmentOptions.Left, 64, 600);
    }

    /// <summary>The tooltip box at the end of the panel, as the game draws one: dark box, gold section titles.
    /// The tooltips of the shown item go in it (TooltipSection); dropped when nothing does.</summary>
    private static Transform _tipBox;

    private static Transform TipBox(Transform col)
    {
        var go = new GameObject("GameTooltip", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(col, false);
        go.AddComponent<Image>().color = new Color(0.04f, 0.04f, 0.04f, 0.96f);
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.padding = new RectOffset { left = 12, right = 12, top = 8, bottom = 10 };
        v.spacing = 2; v.childForceExpandWidth = true; v.childForceExpandHeight = false;
        v.childControlWidth = true; v.childControlHeight = true;
        _panelRows.Add(("Tooltip", go.GetComponent<RectTransform>(), true));
        return go.transform;
    }

    /// <summary>Drop the tooltip box when no tooltip went in it.</summary>
    private static void CloseTipBox()
    {
        if (_tipBox != null && _tipBox.childCount == 0)
        {
            _tipBox.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(_tipBox.gameObject);
        }
        _tipBox = null;
    }

    private static void Section(Transform col, string text) => Label(col, text, 15, Text, TextAlignmentOptions.Left, 24);

    // ---------- the panel: the same rows for every slot, greyed when they don't apply ----------

    /// <summary>A key box: what it sets (title), the key (gold: set in the mod; grey: inherited), the Backspace hint.
    /// No click: greyed (this slot has no such key).</summary>
    private sealed class KeyBox
    {
        public string Title, Shown;
        public Action Click;
        /// <summary>Shown but not the key in use (the other box's key wins).</summary>
        public bool Overridden;
    }

    /// <summary>A row of choices; null in the panel: greyed.</summary>
    private sealed class Seg
    {
        public string Note;
        public int Current = -1;
        public Action<int> Pick;
    }

    /// <summary>The panel: left key box, this unit or building only; right key box, every unit (or building) with
    /// this slot. The left one wins when set.</summary>
    private sealed class PanelSpec
    {
        public KeyBox Left, Right;
        public Seg Cast, Auto, Multi;
        public string ResetText; public Action Reset;
        /// <summary>Anything only this slot has (more ability keys, a warning), after the fixed rows.</summary>
        public Action<Transform> Extra;
    }

    /// <summary>The panel's fixed rows, top to bottom, with whether they apply (for tests: same rows, same place).</summary>
    private static readonly List<(string name, RectTransform rt, bool on)> _panelRows = new();
    private static RectTransform _panelCol;

    private const float KeyW = 340;
    private static readonly Color Off = Hex("252A31");
    private static readonly string[] CastOpts = { "Default", "Quick-cast", "Click to confirm" }, AutoOpts = { "Default", "On", "Off" },
        MultiOpts = { "Default", "All units", "Closest unit" };

    private static void DrawPanel(Transform col, PanelSpec m)
    {
        _panelCol = col.GetComponent<RectTransform>();
        Section(col, "Hotkeys");
        var keys = Row(col, 72);
        _panelRows.Add(("Hotkeys", keys.GetComponent<RectTransform>(), m.Left?.Click != null || m.Right?.Click != null));
        DrawKeyBox(keys, m.Left);
        DrawKeyBox(keys, m.Right);
        DrawSeg(col, "Cast mode", CastOpts, m.Cast);
        DrawSeg(col, "Auto-cast at spawn", AutoOpts, m.Auto);
        DrawSeg(col, "Ability multicast", MultiOpts, m.Multi);
        var buttons = Row(col, 34);
        _panelRows.Add(("Reset", buttons.GetComponent<RectTransform>(), m.Reset != null));
        var rb = Button(buttons, m.ResetText ?? "Reset", () => m.Reset?.Invoke(), KeyW, 32, m.Reset != null ? Panel2 : Off);
        if (m.Reset == null) rb.GetComponentInChildren<TextMeshProUGUI>().color = Dim;
        m.Extra?.Invoke(col);
        ConflictBox(col);
        _tipBox = TipBox(col);
    }

    private static readonly List<string> _panelBoxes = new();

    private static void DrawKeyBox(Transform row, KeyBox k)
    {
        var on = k?.Click != null;
        _panelBoxes.Add($"[{k?.Title}{(on ? "" : " off")}{(k?.Overridden == true ? " overridden" : "")}]");
        var shown = k?.Overridden == true ? $"<color=#6B737C><s>{StripColor(k.Shown)}</s></color>" : k?.Shown;
        var text = on
            ? $"<size=11><color=#9AA3AD>{k.Title}</color></size>\n<size=26>{shown}</size>"
            : $"<size=11><color=#5C636B>{k?.Title ?? ""}</color></size>\n<size=26><color=#5C636B>—</color></size>";
        Button(row, text, () => k?.Click?.Invoke(), KeyW, 72, on ? Bg : Off);
    }

    private static string StripColor(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", "</?color[^>]*>", "");

    /// <summary>A row of 2-3 choices; the current one gold. Null: greyed, nothing current.</summary>
    private static void DrawSeg(Transform col, string label, string[] options, Seg s)
    {
        Label(col, $"{label}   <size=12><color=#9AA3AD>{s?.Note ?? ""}</color></size>", 15, s != null ? Text : Dim, TextAlignmentOptions.Left, 22);
        var row = Row(col, 32);
        _panelRows.Add((label, row.GetComponent<RectTransform>(), s != null));
        for (var i = 0; i < options.Length; i++)
        {
            var k = i;
            var b = Button(row, options[i], () => s?.Pick?.Invoke(k), 160, 30, s == null ? Off : i == s.Current ? Gold : Panel2);
            if (s == null) b.GetComponentInChildren<TextMeshProUGUI>().color = Dim;
        }
    }

    /// <summary>For tests: the rows of the shown panel and their place, after layout ("Hotkeys@-90 on").</summary>
    private static string PanelRowsText()
    {
        if (_panelRows.Count == 0 || _panelCol == null || _panelCol.WasCollected) return "none";
        var boxes = "boxes " + string.Join(" ", _panelBoxes) + ", ";
        try
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_panelCol);
            var top = _panelRows[0].rt.anchoredPosition.y;
            return boxes + string.Join(", ", _panelRows.Where(r => r.rt != null && !r.rt.WasCollected)
                .Select(r => $"{r.name}@{Mathf.RoundToInt(top - r.rt.anchoredPosition.y)}{(r.on ? "" : " off")}"));
        }
        catch (Exception e) { return "error " + e.Message; }
    }

    private static string KeyText(Chord c, bool mine) =>
        c.Valid ? (mine ? $"<color=#F2C26B>{c.ToLabel()}</color>" : c.ToLabel()) : "<color=#9AA3AD>Unbound</color>";

    private static Chord GameChord(string path)
    {
        if (_actionChords.TryGetValue(path, out var c)) return c;
        return _actionChords[path] = GameActionChord(path);
    }

    /// <summary>A game action's key box (every unit or building): click to capture, Backspace for no key.</summary>
    private static KeyBox ActionBox(Profile p, string title, string label, string path) => new()
    {
        Title = title, Shown = KeyText(ActionChord(p, path), p.GameActionKeys.ContainsKey(path)),
        Click = () => CaptureActionKey(label, path),
    };

    private static void ResetAction(PanelSpec m, Profile p, string path)
    {
        m.ResetText = "Reset to the game's key";
        if (!string.IsNullOrEmpty(path) && p.GameActionKeys.TryGetValue(path, out var ov) && !string.IsNullOrWhiteSpace(ov))
        {
            var saved = p.GameActionKeys;
            p.GameActionKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _actionChords.Remove(path);
            var suspended = GameActions.Suspend();
            Chord gameDef;
            try { gameDef = ActionChord(p, path); }
            finally { _actionChords.Remove(path); GameActions.Resume(suspended); p.GameActionKeys = saved; }
            if (Chord.Parse(ov).ToProfileString() != gameDef.ToProfileString())
                m.Reset = () => Edit(pp => pp.GameActionKeys.Remove(path));
        }
    }

    /// <summary>A unit override's key (this unit only). Unset: the slot's key, dimmed.</summary>
    private static Chord UnitKey(Profile p, string unit, string id) =>
        p.Units.TryGetValue(UnitCatalog.PlanKey(unit), out var u) && u != null && u.TryGetValue(id, out var s) && s?.Key != null ? Chord.Parse(s.Key) : default;

    private static void SetUnitKey(Profile pp, string unit, string id, Chord c)
    {
        unit = UnitCatalog.PlanKey(unit);
        if (c.Valid)
        {
            if (!pp.Units.TryGetValue(unit, out var u) || u == null) pp.Units[unit] = u = new();
            if (!u.TryGetValue(id, out var st) || st == null) u[id] = st = new();
            st.Key = c.ToProfileString();
        }
        else if (pp.Units.TryGetValue(unit, out var u) && u != null && u.TryGetValue(id, out var st) && st != null)
        {
            st.Key = null;
            if (Empty(st)) u.Remove(id);
            if (u.Count == 0) pp.Units.Remove(unit);
        }
    }

    /// <summary>A card slot's key on every unit (the generic layout, first read from the game's Controls menu).</summary>
    private static KeyBox SlotBox(Profile p, string slot, bool overridden)
    {
        // A building's slot is a game action of the Structure Hotkeys: the same setting as its row in the Global tab.
        // Named by the slot, not the action: the game's name (Demolish, Set Rally Point) is what most buildings put
        // there, but a Sentry Pylon's first order slot is its Teleportation Matrix.
        if (slot.StartsWith("Structure_"))
        {
            var path = StructurePath(slot);
            var name = StructureSlotName(slot);
            var box = ActionBox(p, $"{name} · every building", $"{name} (every building)", path);
            box.Overridden = overridden;
            return box;
        }
        p.GenericUnitLayout.TryGetValue(slot, out var g);
        var generic = string.IsNullOrWhiteSpace(g) ? Bindings.SlotChordAnywhere(slot) : Chord.Parse(g);
        return new KeyBox
        {
            Title = $"{slot} · every unit", Shown = KeyText(generic, !string.IsNullOrWhiteSpace(g)), Overridden = overridden,
            Click = () => StartCapture($"Key for {slot} (every unit's card)", false,
                (c, _) => Edit(pp => { if (c.Valid) pp.GenericUnitLayout[slot] = c.ToProfileString(); else pp.GenericUnitLayout.Remove(slot); })),
        };
    }

    /// <summary>The card slot each planned upgrade's first ability lands in (null: no ability), as PlannedAbilityKeys
    /// counts them: from the first option slot, in plan order, research left out.</summary>
    private static string PlannedSlot(CatalogUnit unit, List<string> plan, int i)
    {
        var next = unit.FirstOptionSlot;
        for (var j = 0; j < plan.Count; j++)
        {
            if (UnitCatalog.IsResearch(plan[j])) continue;
            var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, plan[j], StringComparison.OrdinalIgnoreCase));
            if (up == null || up.Abilities.Count == 0) { if (j == i) return null; continue; }
            if (j == i) return $"Order_Slot_{next}";
            next += up.Abilities.Count;
        }
        return null;
    }

    /// <summary>The key box of an ability an upgrade gives, for this unit only (none for a passive ability).</summary>
    private static KeyBox AbilityBox(CatalogButton a, CatalogUnit unit, Profile p)
    {
        var id = a.OrderId;
        if (UnitCatalog.IsPassive(id)) return new KeyBox { Title = $"{a.Name ?? id} · passive" };
        var key = UnitKey(p, unit.Id, id);
        return new KeyBox
        {
            Title = $"{a.Name ?? id} · {unit.Name} only", Shown = key.Valid ? $"<color=#F2C26B>{key.ToLabel()}</color>" : "<color=#6B737C>—</color>",
            Click = () => StartCapture($"Key for {a.Name ?? id} ({unit.Name})", false, (c, _) => Edit(pp => SetUnitKey(pp, unit.Id, id, c))),
        };
    }

    /// <summary>An ability's cast mode, auto-cast (when it can) and multicast rows, for the shown unit.</summary>
    private static void AbilitySegs(PanelSpec m, Profile p, string orderId, bool canAuto)
    {
        var s = Settings(p, orderId, false);
        m.Cast = new Seg
        {
            Note = $"now {(p.QuickCastFor(_unit, orderId) ? "quick-cast" : "click to confirm")}", Current = s?.QuickCast == null ? 0 : s.QuickCast.Value ? 1 : 2,
            Pick = k => Edit(pp => Settings(pp, orderId, true).QuickCast = k == 0 ? (bool?)null : k == 1),
        };
        if (canAuto)
            m.Auto = new Seg
            {
                Note = $"now {(p.AutoCastDefault(_unit, orderId) ? "on" : "off")}", Current = s?.AutoCastByDefault == null ? 0 : s.AutoCastByDefault.Value ? 1 : 2,
                Pick = k => Edit(pp => Settings(pp, orderId, true).AutoCastByDefault = k == 0 ? (bool?)null : k == 1),
            };
        m.Multi = new Seg
        {
            Note = $"now {MulticastName(p.SeveralUnitsFor(_unit, orderId))}",
            Current = Profile.ParseMode(s?.SeveralUnits) switch { SeveralUnitsMode.All => 1, SeveralUnitsMode.Closest => 2, _ => 0 },
            Pick = k => Edit(pp => Settings(pp, orderId, true).SeveralUnits = k switch { 1 => "All", 2 => "Closest", _ => null }),
        };
    }

    private static void BuildInspector(Transform col, Entry e, Profile p)
    {
        var orderId = e.OrderId;
        var shown = UnitCatalog.Get(_unit);
        InspectorHead(col, e, e.Slot.StartsWith("Order_Slot") && SlotIndex(e.Slot) >= 5 ? $"Skills & upgrades · {e.Slot}" : $"Orders · {e.Slot}");
        var m = new PanelSpec();
        if (e.Passive)
        {
            // A weapon or a passive ability: the game keeps its card slot and shows no key.
            m.Left = new KeyBox { Title = e.IsAbility ? "Passive ability · no key" : "Weapon · no key" };
            m.Right = new KeyBox { Title = $"Slot · every unit" };
            DrawPanel(col, m);
            return;
        }
        var s = Settings(p, orderId, false);
        var own = UnitKey(p, _unit, orderId);
        p.GenericUnitLayout.TryGetValue(e.Slot, out var g);
        var generic = string.IsNullOrWhiteSpace(g) ? GameKey(e) : Chord.Parse(g);
        var slot = e.Slot;
        m.Left = new KeyBox
        {
            Title = $"{shown?.Name ?? _unit} only", Shown = own.Valid ? $"<color=#F2C26B>{own.ToLabel()}</color>" : "<color=#6B737C>—</color>",
            Click = () => StartCapture($"Key for {e.Name ?? orderId} ({shown?.Name ?? _unit} only)", false, (c, _) => Edit(pp => SetUnitKey(pp, _unit, orderId, c))),
        };
        m.Right = SlotBox(p, slot, own.Valid);
        if (e.IsAbility) AbilitySegs(m, p, orderId, e.CanAutoCast);
        m.ResetText = "Reset to the slot's key";
        if (own.Valid) m.Reset = () => Edit(pp => SetUnitKey(pp, _unit, orderId, default));
        else if (slot.StartsWith("Structure_")) ResetAction(m, p, StructurePath(slot));
        DrawPanel(col, m);
    }

    /// <summary>The key a building gives one of its production units (a unit override keyed by the building).</summary>
    private static Chord ProdOverride(Profile p, string building, CatalogUpgrade unit)
    {
        if (!p.Units.TryGetValue(building, out var u) || u == null) return default;
        foreach (var id in unit.AllIds) // the Character slot: whichever character has a key
            if (u.TryGetValue(id, out var s) && s?.Key != null) return Chord.Parse(s.Key);
        return default;
    }

    /// <summary>A production slot's key at this building: its own, else the slot's key (every building).</summary>
    private static (string text, bool mine) ProdKey(Profile p, CatalogUnit building, int i)
    {
        var own = ProdOverride(p, building.Id, building.Production[i]);
        if (own.Valid) return (own.ToShortString(), true);
        return i < 10 ? ActionKey(p, $"InGameStructureCommands/Structure_Slot_{i}") : ("", false);
    }

    private static void Head(Transform col, string icon, string name, string where) =>
        InspectorHead(col, new Entry { Icon = icon, Name = name }, where);

    /// <summary>The right panel for a slot that isn't a card button: production, research, build menu, a wargear
    /// option or a planned upgrade. False when the slot id isn't one of those (or is out of range).</summary>
    private static bool BuildSlotInspector(Transform col, CatalogUnit unit, Profile p)
    {
        var colon = _slot?.IndexOf(':') ?? -1;
        if (colon <= 0) return false;
        var kind = _slot.Substring(0, colon);
        var arg = _slot.Substring(colon + 1);
        var hasIndex = int.TryParse(arg, out var i) && i >= 0;
        if (kind is "prod" or "build" or "res" or "plan" && !hasIndex) return false;
        var m = new PanelSpec();
        switch (kind)
        {
            case "prod":
            {
                if (i >= unit.Production.Count) return false;
                var pu = unit.Production[i];
                var cu = UnitCatalog.Get(pu.Id);
                var name = pu.Ids != null ? pu.Name : cu?.Name ?? pu.Name;
                Head(col, cu?.Portrait, name, $"Production · slot {i + 1}");
                // This building only: a unit override keyed by the building (the mod presses the production button).
                // The Character slot sets it for every character (the HQ offers the one picked before the battle).
                var bid = unit.Id; var uids = pu.AllIds.ToList();
                var own = ProdOverride(p, bid, pu);
                var path = $"InGameStructureCommands/Structure_Slot_{i}";
                var slotKey = i < 10 ? ActionChord(p, path) : default;
                m.Left = new KeyBox
                {
                    Title = $"{unit.Name} only", Shown = own.Valid ? $"<color=#F2C26B>{own.ToLabel()}</color>" : KeyText(slotKey, false),
                    Click = () => StartCapture($"Key for {name} at {unit.Name} only", false, (c, _) => Edit(pp => SetProdKey(pp, bid, uids, c))),
                };
                if (i < 10)
                {
                    m.Right = ActionBox(p, $"Slot {i + 1} · every building", $"Production slot {i + 1} (every building)", path);
                    m.Right.Overridden = own.Valid;
                }
                else m.Right = new KeyBox { Title = $"Slot {i + 1} · the game has no key" };
                m.ResetText = "Reset to the slot's key";
                var prodDef = i < 10 ? ActionChord(p, path) : default;
                if (own.Valid && own.ToProfileString() != prodDef.ToProfileString()) m.Reset = () => Edit(pp => SetProdKey(pp, bid, uids, default));
                else if (i < 10 && p.GameActionKeys.TryGetValue(path, out var pov) && !string.IsNullOrWhiteSpace(pov))
                {
                    var saved = p.GameActionKeys;
                    p.GameActionKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    _actionChords.Remove(path);
                    var suspended = GameActions.Suspend();
                    Chord gameDef;
                    try { gameDef = ActionChord(p, path); }
                    finally { _actionChords.Remove(path); GameActions.Resume(suspended); p.GameActionKeys = saved; }
                    if (Chord.Parse(pov).ToProfileString() != gameDef.ToProfileString())
                    {
                        m.ResetText = "Reset to the game's key";
                        m.Reset = () => Edit(pp => pp.GameActionKeys.Remove(path));
                    }
                }
                break;
            }
            case "build":
            {
                if (i >= unit.BuildMenu.Count) return false;
                var b = unit.BuildMenu[i];
                var cb = UnitCatalog.Get(b.Id);
                Head(col, cb?.Portrait ?? b.Icon, cb?.Name ?? b.Name, $"Build menu · slot {i + 1}");
                var path = $"InGameCommandsBuilding/Building_Slot_{i}";
                var menuId = BuildMenuKeys.Prefix + unit.Faction; var sid = b.Id;
                var own = UnitKey(p, menuId, sid);
                var fname = Pretty(unit.Faction);
                m.Left = new KeyBox
                {
                    Title = $"{fname} build menu only", Shown = own.Valid ? $"<color=#F2C26B>{own.ToLabel()}</color>" : "<color=#6B737C>—</color>",
                    Click = () => StartCapture($"Key for {cb?.Name ?? b.Name} ({fname} build menu only)", false, (c, _) => Edit(pp => SetUnitKey(pp, menuId, sid, c))),
                };
                if (i < 10)
                {
                    m.Right = ActionBox(p, $"Slot {i + 1} · every build menu", $"Build menu slot {i + 1} (every faction)", path);
                    m.Right.Overridden = own.Valid;
                    ResetAction(m, p, path);
                }
                else m.Right = new KeyBox { Title = $"Slot {i + 1} · the game has no key" };
                var buildDef = i < 10 ? ActionChord(p, path) : default;
                if (own.Valid && own.ToProfileString() != buildDef.ToProfileString()) { m.ResetText = "Reset to the slot's key"; m.Reset = () => Edit(pp => SetUnitKey(pp, menuId, sid, default)); }
                break;
            }
            case "res":
            {
                var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
                if (i >= research.Count) return false;
                var r = research[i];
                Head(col, r.Icon, r.Name, $"Research · {unit.Name}");
                var path = $"InGameStructureCommands/Structure_Research_{i}";
                if (i < 5)
                {
                    m.Right = ActionBox(p, $"Research slot {i + 1} · every building", $"Research slot {i + 1} (every building)", path);
                    ResetAction(m, p, path);
                }
                else m.Right = new KeyBox { Title = $"Research slot {i + 1} · the game has no key" };
                break;
            }
            case "opt":
            {
                // "opt:upgrade" (first menu button) or "opt:upgrade@slot" (that Wargear_Slot button).
                var optId = arg;
                var optIndex = -1;
                var at = arg.LastIndexOf('@');
                if (at > 0 && int.TryParse(arg.Substring(at + 1), out var mi)) { optId = arg.Substring(0, at); optIndex = mi; }
                var options = WargearOptions(unit);
                var oi = optIndex >= 0 && optIndex < options.Count &&
                         string.Equals(options[optIndex].up.Id, optId, StringComparison.OrdinalIgnoreCase)
                    ? optIndex
                    : options.FindIndex(o => string.Equals(o.up.Id, optId, StringComparison.OrdinalIgnoreCase));
                if (oi < 0) return false;
                var up = options[oi].up;
                // A chain of tiers (Sensorium I → III) is one place on the building: one key for all its tiers.
                var place = unit.IsBuilding ? UpgradePlaces(unit).FirstOrDefault(pl => pl.Any(x => x.Id == up.Id)) : null;
                var tiers = place != null && place.Count > 1 ? place.Select(x => x.Id).ToList() : new List<string> { up.Id };
                if (tiers.Count > 1) up = place[0];
                var upName = tiers.Count > 1 ? ChainName(place) : up.Name;
                Head(col, up.Icon, upName, tiers.Count > 1
                    ? $"Upgrade - {unit.Name}"
                    : $"{(unit.IsBuilding ? "Upgrade" : "Wargear")} · {unit.Name}");
                // Click the icon to plan it, a planned one to take it out (the panel shows what it is and its keys).
                string where, path, label;
                if (unit.IsBuilding)
                {
                    var bi = UpgradePlaces(unit).FindIndex(pl => pl.Any(x => x.Id == up.Id));
                    (where, path, label) = bi >= 0 && bi < 4
                        ? ("Upgrade place · every building", $"InGameStructureCommands/Structure_Skill_{bi}", $"Building upgrade {bi + 1} (every building)")
                        : ("Upgrade place · the game has no key", null, null);
                }
                else
                    (where, path, label) = oi < 10
                        ? ("Wargear menu · every unit", $"InGameCommandsWargear/Wargear_Slot_{oi}", $"Wargear menu option {oi + 1} (every unit)")
                        : ("Wargear menu · the game has no key", null, null);
                // The option is the upgrade: its keys buy it (the ability it gives has its own, on the card).
                var own = UnitKey(p, unit.Id, up.Id);
                var uid = unit.Id;
                m.Left = new KeyBox
                {
                    Title = $"{upName} - {unit.Name} only", Shown = own.Valid ? $"<color=#F2C26B>{own.ToLabel()}</color>" : "<color=#6B737C>—</color>",
                    Click = () => StartCapture($"Key for {upName} ({unit.Name} only)", false, (c, _) => Edit(pp => { foreach (var t in tiers) SetUnitKey(pp, uid, t, c); })),
                };
                if (path != null)
                {
                    m.Right = ActionBox(p, where, label, path);
                    m.Right.Overridden = own.Valid;
                    ResetAction(m, p, path);
                }
                else m.Right = new KeyBox { Title = where };
                var optDef = path != null ? ActionChord(p, path) : default;
                if (own.Valid && own.ToProfileString() != optDef.ToProfileString()) { m.ResetText = unit.IsBuilding ? "Reset to the place's key" : "Reset to the menu's key"; m.Reset = () => Edit(pp => { foreach (var t in tiers) SetUnitKey(pp, uid, t, default); }); }
                break;
            }
            case "plan":
            {
                var plan = p.PlanFor(unit.Id, _plan);
                if (i >= plan.Count) return false;
                var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, plan[i], StringComparison.OrdinalIgnoreCase));
                Head(col, up?.Icon, up?.Name ?? plan[i], $"Upgrade plan · #{i + 1}");
                var abilities = up?.Abilities.ToList() ?? new List<CatalogButton>();
                // A planned item on the card is the ability it will give: its key for this unit, and the key of the
                // card slot it lands in (every unit).
                m.Left = abilities.Count > 0 ? AbilityBox(abilities[0], unit, p) : new KeyBox { Title = "No ability" };
                var landsIn = PlannedSlot(unit, plan, i);
                var passive = abilities.Count == 0 || UnitCatalog.IsPassive(abilities[0].OrderId);
                m.Right = landsIn != null && !passive ? SlotBox(p, landsIn, UnitKey(p, unit.Id, abilities[0].OrderId).Valid) : new KeyBox { Title = landsIn != null ? $"{landsIn} · every unit" : "Card slot · every unit" };
                if (!passive)
                {
                    AbilitySegs(m, p, abilities[0].OrderId, abilities[0].CanAutoCast);
                    var aid = abilities[0].OrderId;
                    m.ResetText = "Reset to the slot's key";
                    if (UnitKey(p, unit.Id, aid).Valid) m.Reset = () => Edit(pp => SetUnitKey(pp, unit.Id, aid, default));
                }
                var (wmine, widx, wat) = WargearPlan(unit, p);
                var w = widx.IndexOf(i);
                string warn = null;
                if (!unit.IsBuilding && w >= 0 && wat[w] < 0)
                {
                    var holder = SlotHolder(unit, wmine, wat, plan[i]);
                    var held = holder >= 0 ? unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, wmine[holder], StringComparison.OrdinalIgnoreCase))?.Name ?? wmine[holder] : null;
                    warn = held != null
                        ? $"No slot for it: it goes in the same slot as #{holder + 1} {held}, and a unit gets one upgrade per slot. The plan's key skips it. Take one of the two out."
                        : "No slot offers it: the plan's key skips it.";
                }
                m.Extra = c =>
                {
                    for (var a = 1; a < abilities.Count; a++) DrawKeyBox(Row(c, 72), AbilityBox(abilities[a], unit, p));
                    if (warn != null) Label(c, warn, 14, Bad, TextAlignmentOptions.TopLeft, 60);
                };
                break;
            }
            default: return false;
        }
        DrawPanel(col, m);
        return true;
    }

    private static void SetProdKey(Profile pp, string bid, List<string> uids, Chord c)
    {
        foreach (var uid in uids)
        {
            if (c.Valid)
            {
                if (!pp.Units.TryGetValue(bid, out var u) || u == null) pp.Units[bid] = u = new();
                if (!u.TryGetValue(uid, out var st) || st == null) u[uid] = st = new();
                st.Key = c.ToProfileString();
            }
            else if (pp.Units.TryGetValue(bid, out var u) && u != null && u.TryGetValue(uid, out var st) && st != null)
            {
                st.Key = null;
                if (Empty(st)) u.Remove(uid);
                if (u.Count == 0) pp.Units.Remove(bid);
            }
        }
    }

    /// <summary>The tooltip of the slot shown by BuildSlotInspector: the unit, structure, research or upgrade, then
    /// the abilities an upgrade gives.</summary>
    private static void SlotTooltip(Transform col, CatalogUnit unit, Profile p)
    {
        var colon = _slot?.IndexOf(':') ?? -1;
        if (colon <= 0) return;
        var kind = _slot.Substring(0, colon);
        var arg = _slot.Substring(colon + 1);
        var hasIndex = int.TryParse(arg, out var i) && i >= 0;
        if (kind is "prod" or "build" or "res" or "plan" && !hasIndex) return;
        string upId = null;
        switch (kind)
        {
            case "prod": if (i < unit.Production.Count) TooltipSection(col, "unit", unit.Production[i].Id, unit.Production[i].Name); return;
            case "build": if (i < unit.BuildMenu.Count) TooltipSection(col, "unit", unit.BuildMenu[i].Id, unit.BuildMenu[i].Name); return;
            case "res":
            {
                var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
                if (i < research.Count) TooltipSection(col, "research", research[i].Id, research[i].Name);
                return;
            }
            case "opt":
            {
                var at = arg.LastIndexOf('@');
                upId = at > 0 && int.TryParse(arg.Substring(at + 1), out _) ? arg.Substring(0, at) : arg;
                break;
            }
            case "plan": { var plan = p.PlanFor(unit.Id, _plan); if (i < plan.Count) upId = plan[i]; break; }
        }
        if (upId == null) return;
        var up = unit.Upgrades.FirstOrDefault(x => string.Equals(x.Id, upId, StringComparison.OrdinalIgnoreCase));
        // The upgrade's data already covers the abilities it gives: each ability shows only what is new.
        var seen = new HashSet<string>();
        TooltipSection(col, "upgrade", upId, up?.Name, seen: seen);
        foreach (var a in up?.Abilities ?? new List<CatalogButton>()) TooltipSection(col, "ability", a.OrderId, a.Name, seen: seen);
    }

    private static readonly List<string> _shownTips = new();
    private static bool _allData;

    /// <summary>The game's tooltip text, then every value of the item's game data (what the game doesn't show too).</summary>
    /// <param name="seen">Text and data lines already shown above (an upgrade before the abilities it gives):
    /// left out here, and the whole block shrinks to its raw-data button when nothing new is left.</param>
    private static void TooltipSection(Transform col, string kind, string id, string name, bool withText = true, HashSet<string> seen = null)
    {
        var tip = Tooltips.For(kind, id);
        if (tip == null) { _shownTips.Add($"{kind} {id}: no data"); return; }
        var text = withText && !string.IsNullOrWhiteSpace(tip.Text) ? tip.Text.Trim() : null;
        if (text != null && seen != null && !seen.Add(text)) text = null;
        // A section title that only says what the item is (the upgrade's "Gives X" covers an ability's "Ability").
        var sections = tip.Stats.Select(sec => (sec.Title, Lines: sec.Lines.Where(l => seen == null || seen.Add(l)).ToList()))
            .Where(x => x.Lines.Count > 0).ToList();
        var nothingNew = seen != null && text == null && sections.Count == 0;
        _shownTips.Add($"{kind} {id}: text {(string.IsNullOrWhiteSpace(tip.Text) ? "none" : "yes")}{(nothingNew ? "; all shown above" : "")}; " +
                       string.Join("; ", sections.SelectMany(x => x.Lines.Select(l => $"{x.Title}: {l}"))) + "; " +
                       string.Join("; ", tip.Details.Select(d => $"{d.name}={d.value}")));
        if (!nothingNew)
        {
            // In the game-style box under the title when there is one; a later part (an ability the upgrade
            // gives) is titled with its name.
            var box = _tipBox ?? col;
            if (_tipBox == null) Section(col, withText ? $"Tooltip · {name ?? id}" : $"Game data · {name ?? id}");
            else if (box.childCount > 0) Label(box, $"<color=#F0E6D0>{name ?? id}</color>", 16, Text, TextAlignmentOptions.Left, 28);
            if (text != null) Label(box, text, 14, new Color(0.9f, 0.89f, 0.85f, 1), TextAlignmentOptions.TopLeft);
            foreach (var (title, lines) in sections)
            {
                Label(box, $"<color=#E0BF63>{title}</color>", 15, Text, TextAlignmentOptions.Left, 24);
                Label(box, string.Join("\n", lines), 13, new Color(0.9f, 0.89f, 0.85f, 1), TextAlignmentOptions.TopLeft);
            }
        }
        if (tip.Details.Count > 0)
        {
            var what = nothingNew ? $"the ability's game data, {name ?? id}" : "game data";
            Button(col, (_allData ? "Hide" : "Show") + $" all {what} ({tip.Details.Count} values)", () => { _allData = !_allData; Refresh(); }, 300, 28, Panel2);
            if (_allData)
                Label(col, string.Join("\n", tip.Details.Select(d => $"{d.name}: <color=#F2C26B>{d.value}</color>")), 12, Dim, TextAlignmentOptions.TopLeft);
        }
        Label(col, $"<color=#6B737C>{id}</color>", 11, Dim, TextAlignmentOptions.Left, 18);
    }

    /// <summary>The abilities an upgrade gives, each with its key for every unit that has it (an ability override).</summary>
    private static void MovePlanItem(Profile p, string unit, int n, int by)
    {
        unit = UnitCatalog.PlanKey(unit);
        var flat = p.PlanFor(unit, _plan);
        var m = n + by;
        if (n < 0 || n >= flat.Count || m < 0 || m >= flat.Count) return;
        (flat[n], flat[m]) = (flat[m], flat[n]);
        p.Plans(_plan)[unit] = flat;
        _slot = "plan:" + m;
    }

    private static void BuildCommandInspector(Transform col, Entry e, Profile p)
    {
        var m = new PanelSpec();
        if (e.Command != null && ModCommands.TryGetValue(e.Command, out var mc))
        {
            InspectorHead(col, e, "Mod hotkey · every unit");
            var mk = Chord.Parse(mc.get(p));
            m.Left = new KeyBox { Title = "This unit only" };
            m.Right = new KeyBox
            {
                Title = "Mod hotkey · every unit", Shown = KeyText(mk, mk.Valid),
                Click = () => StartCapture($"Key for {e.Name}", false, (c, _) => Edit(pp => mc.set(pp, c.Valid ? c.ToProfileString() : ""))),
            };
            m.ResetText = "Clear";
            if (mk.Valid) m.Reset = () => Edit(pp => mc.set(pp, ""));
            DrawPanel(col, m);
            return;
        }
        InspectorHead(col, e, "Game command · every unit");
        m.Left = new KeyBox { Title = "This unit only" };
        if (string.IsNullOrEmpty(e.Command)) m.Right = new KeyBox { Title = "The game has no key for it" };
        else
        {
            var path = e.Command;
            m.Right = ActionBox(p, "Game command · every unit", $"{e.Name} (game command {path})", path);
            ResetAction(m, p, path);
        }
        DrawPanel(col, m);
    }

    // ---------- Global tab ----------

    /// <summary>The HUD card with no unit: the orders row, the ability slots, the stance column and attach. A slot
    /// key goes to GenericUnitLayout (every unit's card), the stances to the mod's stance keys, the combat style
    /// and attach buttons to the game's own actions.</summary>
    private static void DefaultCard(Transform parent, Profile p)
    {
        var holder = new GameObject("DefaultCard", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        holder.transform.SetParent(parent, false);
        var le = holder.AddComponent<LayoutElement>();
        le.preferredHeight = 430 * S; le.minHeight = 430 * S;
        var card = holder.GetComponent<RectTransform>();
        var grey = new Color(0.78f, 0.78f, 0.78f, 1);

        void SlotButton(string slot, string icon, string name, float x, float y, float w, float h)
        {
            var mine = p.GenericUnitLayout.TryGetValue(slot, out var g) && !string.IsNullOrWhiteSpace(g);
            var key = mine ? Chord.Parse(g) : Bindings.SlotChordAnywhere(slot);
            var label = name;
            HudSlot(card, slot, icon, key.Valid ? key.ToShortString() : "", mine, 1f, x, y, w, h,
                () => StartCapture($"Default key: {label} ({slot}), every unit", false,
                    (c, _) => Edit(pp => { if (c.Valid) pp.GenericUnitLayout[slot] = c.ToProfileString(); else pp.GenericUnitLayout.Remove(slot); })), name, "slot:" + slot);
        }

        // Orders row: retreat, reinforce, attack-move, halt, melee / ranged.
        HudBox(card, "ActionsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 0, 0, 670, 140);
        string[] orderIcons = { "Icon_Order_Retreat", "Icon_Ability_UnitReinforcement", "Icon_Order_AttackMove", "Icon_Order_Halt" };
        string[] orderNames = { "Retreat", "Reinforce", "Attack move", "Halt" };
        for (var i = 0; i < 4; i++) SlotButton($"Order_Slot_{i}", orderIcons[i], orderNames[i], 10 + 130 * i, 10, 120, 120);
        var style = CommandEntry(3);
        var (sk, sm) = string.IsNullOrEmpty(style.Command) ? ("", false) : ActionKey(p, style.Command);
        HudSlot(card, "Style", style.Icon, sk, sm, 1f, 530, 10, 120, 120,
            string.IsNullOrEmpty(style.Command) ? null : () => CaptureActionKey("Melee / ranged (every unit)", style.Command), style.Name);

        // Ability slots (the skills & upgrades row): numbered, the unit's own abilities fill them.
        HudBox(card, "SlotsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", new Color(0.73f, 0.73f, 0.73f, 1), 0, 140, 670, 140);
        for (var i = 0; i < 5; i++)
        {
            SlotButton($"Order_Slot_{5 + i}", null, $"Ability {i + 1}", 10 + 130 * i, 150, 120, 120);
        }

        // Stance column: the mod's stance keys, then attach.
        HudBox(card, "StancesBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 670, 0, 130, 420);
        for (var i = 0; i < 3; i++)
        {
            var cmd = StanceCommands[i];
            var (get, set) = ModCommands[cmd];
            var c = Chord.Parse(get(p));
            var nm = Commands[i].name;
            HudSlot(card, "Stance", Commands[i].icons[0], c.Valid ? c.ToShortString() : "", c.Valid, 1f, 680, 10 + 100 * i, 110, 92,
                () => StartCapture($"{nm} (every unit)", false, (k, _) => Edit(pp => set(pp, k.Valid ? k.ToProfileString() : ""))), nm, "mod:" + cmd);
        }
        var attach = CommandEntry(4);
        var (ak, am) = string.IsNullOrEmpty(attach.Command) ? ("", false) : ActionKey(p, attach.Command);
        HudSlot(card, "Attach", attach.Icon, ak, am, 1f, 680, 310, 110, 100,
            string.IsNullOrEmpty(attach.Command) ? null : () => CaptureActionKey("Attach to hero (every unit)", attach.Command), attach.Name);
    }

    private static readonly HashSet<string> _closedGroups = new();
    private static List<KeyConflict> _globalConflicts = new();
    private static readonly HashSet<string> _conflicted = new();
    // A conflict line was clicked: the row to show (scrolled into view once) and highlight.
    private static string _focus;
    private static bool _focusScroll;
    private static readonly Dictionary<string, (RectTransform row, string list)> _rowOf = new();

    private static void BuildGlobal()
    {
        var p = Engine.Profile;
        _rowOf.Clear();
        _globalConflicts = KeyConflicts.Global(p);
        _conflicted.Clear();
        foreach (var c in _globalConflicts) foreach (var i in c.Items) _conflicted.Add(i.target);
        _badKeys.Clear();
        foreach (var t in _conflicted) _badKeys.Add(t);
        if (_focusScroll && _focus != null && _focus.StartsWith("game:"))
        {
            var fk = GameKeys.All()?.FirstOrDefault(k => "game:" + k.Path == _focus);
            if (fk != null) _closedGroups.Remove(fk.Group);
        }
        var left = Scroll(_body, new Vector2(0, 0), new Vector2(0.5f, 1), Vector2.zero, new Vector2(-8, 0), "globalLeft");
        BuildGameKeys(left, p);

        var right = Scroll(_body, new Vector2(0.5f, 0), new Vector2(1, 1), new Vector2(8, 0), Vector2.zero, "globalRight");
        if (_globalConflicts.Count > 0)
        {
            Label(right, $"Key conflicts ({_globalConflicts.Count})", 18, Bad, TextAlignmentOptions.Left, 30);
            foreach (var c in _globalConflicts)
            {
                var target = c.Items.Select(i => i.target).FirstOrDefault(t => t.StartsWith("game:")) ?? c.Items[0].target;
                var b = Button(right, $"<color=#E5484D><b>{c.Key.ToLabel()}</b></color>   {string.Join("  ·  ", c.Items.Select(i => i.name))}   " +
                                      $"<color=#9AA3AD><size=12>{c.Effect}</size></color>",
                    () => { _focus = target; _focusScroll = true; Refresh(); }, 560, 30, _focus == target ? GoldDark : Panel2);
                var l = b.GetComponentInChildren<TextMeshProUGUI>();
                l.alignment = TextAlignmentOptions.Left; l.fontSize = 14;
            }
        }
        Label(right, "Default unit card", 18, GoldLight, TextAlignmentOptions.Left, 30);
        DefaultCard(right, p);
        Label(right, "Mod hotkeys", 18, GoldLight, TextAlignmentOptions.Left, 30);
        // The editor's own key (dow4.betterhotkeys.cfg, not the profile): never unbound.
        {
            var r = Row(right, 36);
            Label(r, "Open this editor", 16, Text, TextAlignmentOptions.Left, 30, 260);
            Button(r, Chord.Parse(OpenKey?.Value).ToString(), () => StartCapture("Open this editor", false, (c, _) =>
            {
                if (c.Valid && OpenKey != null) { OpenKey.Value = c.ToProfileString(); Refresh(); }
            }), 200, 32);
        }
        KeyRow(right, "Select closest idle builder", p.SelectIdleBuilders, (pp, v) => pp.SelectIdleBuilders = v, "SelectIdleBuilders");
        KeyRow(right, "Select all army", p.SelectAllArmy, (pp, v) => pp.SelectAllArmy = v, "SelectAllArmy");
        KeyRow(right, "Deploy first reserve", p.DeployFirstReserve, (pp, v) => pp.DeployFirstReserve = v, "DeployFirstReserve");
        KeyRow(right, "Buy upgrade plan", p.BuyUpgradePlan, (pp, v) => pp.BuyUpgradePlan = v, "BuyUpgradePlan");
        KeyRow(right, "Buy upgrade plan 2", p.BuyUpgradePlan2, (pp, v) => pp.BuyUpgradePlan2 = v, "BuyUpgradePlan2");
        KeyRow(right, "Buy upgrade plan 3", p.BuyUpgradePlan3, (pp, v) => pp.BuyUpgradePlan3 = v, "BuyUpgradePlan3");
        KeyRow(right, "Aggressive stance", p.StanceAggressive, (pp, v) => pp.StanceAggressive = v, "StanceAggressive");
        KeyRow(right, "Defensive stance", p.StanceDefensive, (pp, v) => pp.StanceDefensive = v, "StanceDefensive");
        KeyRow(right, "Hold position", p.StanceHold, (pp, v) => pp.StanceHold = v, "StanceHold");
        Label(right, "Mod modifiers", 18, GoldLight, TextAlignmentOptions.Left, 30);
        ModRow(right, "Auto-cast toggle", p.AutoCastToggleModifier, (pp, v) => pp.AutoCastToggleModifier = v);
        ModRow(right, "Remove from control group", p.RemoveFromGroupModifier, (pp, v) => pp.RemoveFromGroupModifier = v);
        Label(right, "Buildings", 18, GoldLight, TextAlignmentOptions.Left, 30);
        foreach (var (id, k) in p.Buildings.ToList())
        {
            var bid = id;
            KeyRow(right, bid, k, (pp, v) => { if (string.IsNullOrEmpty(v)) pp.Buildings.Remove(bid); else pp.Buildings[bid] = v; }, "Building:" + bid.Trim());
        }
        var main = -1;
        try { if (GameState.Selection != null && !GameState.Selection.WasCollected) main = GameState.Selection.MainSelection; } catch { }
        var mainId = GameState.EntityIdentifier(main);
        var isStructure = false;
        try { isStructure = GameState.EntityService?.GetEntityType(main) == KingArt.BattleLib.Entities.EntityType.Structure; } catch { }
        if (isStructure && mainId != null && !p.Buildings.ContainsKey(mainId))
            Button(right, $"Add key for {mainId}", () => StartCapture($"Key for building {mainId}", false,
                (c, _) => Edit(pp => { if (c.Valid) pp.Buildings[mainId] = c.ToProfileString(); })), 560, 34);

        Label(right, "Defaults", 18, GoldLight, TextAlignmentOptions.Left, 30);
        Toggle(right, $"Editor language: {I18n.Display(p.UiLanguage)}",
            () => Edit(pp => pp.UiLanguage = I18n.Next(pp.UiLanguage)));
        var layout = KeyNames.Layout;
        Toggle(right, $"Keyboard layout: {(layout == "Auto" ? $"Auto (system: {KeyNames.SystemLayout})" : layout)}", () => Edit(pp =>
            KeyNames.SwitchLayout(pp, KeyNames.Layouts[(Array.IndexOf(KeyNames.Layouts, layout) + 1) % KeyNames.Layouts.Length])));
        Toggle(right, $"Quick-cast by default: {(p.QuickCast ? "on" : "off")}", () => Edit(pp => pp.QuickCast = !pp.QuickCast));
        Toggle(right, $"Quick-cast attack-move: {(p.QuickAttackMove ? "on" : "off")}", () => Edit(pp => pp.QuickAttackMove = !pp.QuickAttackMove));
        Toggle(right, $"Ability multicast (several selected units have it): {MulticastName(Profile.ParseMode(p.SeveralUnits) ?? SeveralUnitsMode.Default)}",
            () => Edit(pp => pp.SeveralUnits = Profile.ParseMode(pp.SeveralUnits) == SeveralUnitsMode.Closest ? "All" : "Closest"));
        Toggle(right, $"Control groups: {(p.SeveralGroups ? "Several per unit" : "One per unit (game)")}",
            () => Edit(pp => pp.ControlGroupMode = pp.SeveralGroups ? "One" : "Several"));
        Toggle(right, $"Deploy reserve at the cursor: {(p.DeployReserveAtCursor ? "on" : "off")}", () => Edit(pp => pp.DeployReserveAtCursor = !pp.DeployReserveAtCursor));
        Toggle(right, $"Box select leaves builders out (with army units): {(p.BoxSelectSkipsBuilders ? "on" : "off")}", () => Edit(pp => pp.BoxSelectSkipsBuilders = !pp.BoxSelectSkipsBuilders));
        Toggle(right, $"Idle builder hotkey: {(p.IdleBuilderAll ? "all idle builders" : "one per press (nearest first)")}",
            () => Edit(pp => pp.IdleBuilderSelection = pp.IdleBuilderAll ? "One" : "All"));
        Toggle(right, $"Idle builders selected: {(p.IdleBuilderAllBuilders ? "all builders" : "repair-capable only")}",
            () => Edit(pp => pp.IdleBuilderFilter = pp.IdleBuilderAllBuilders ? "Repairers" : "Builders"));

        if (_focusScroll && _focus != null && _rowOf.TryGetValue(_focus, out var focused)) ScrollTo(focused.row, focused.list);
        _focusScroll = false;
    }

    /// <summary>Scroll a list so that the row is near its top.</summary>
    private static void ScrollTo(RectTransform row, string list)
    {
        if (!_scrollViews.TryGetValue(list, out var content)) return;
        try
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            var top = -row.anchoredPosition.y - row.rect.height * (1 - row.pivot.y);
            var view = content.parent.GetComponent<RectTransform>().rect.height;
            var y = Mathf.Clamp(top - 60, 0, Mathf.Max(0, content.rect.height - view));
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, y);
            _scrollY[list] = y;
        }
        catch (Exception e) { Plugin.Dbg($"Editor: scroll to row: {e.Message}"); }
    }

    /// <summary>The row of a conflict target: red key, gold background when a conflict line pointed at it.</summary>
    private static void MarkRow(Transform r, string target, string list)
    {
        _rowOf[target] = (r.GetComponent<RectTransform>(), list);
        if (_focus == target) r.gameObject.AddComponent<Image>().color = GoldDark;
    }

    /// <summary>The game's own hotkeys, as its Controls menu lists them: game key, or the mod's key in gold.</summary>
    private static void BuildGameKeys(Transform col, Profile p)
    {
        Label(col, "Game hotkeys", 18, GoldLight, TextAlignmentOptions.Left, 30);
        var keys = GameKeys.All();
        if (keys == null)
        {
            Label(col, "The game's keys aren't loaded yet (they are once a battle has started).", 14, Dim, TextAlignmentOptions.TopLeft, 40);
            return;
        }
        Button(col, "Reset to game's hotkeys",
            () => { GameKeys.Forget(); var k = GameKeys.All(); if (GameKeys.Complete(k)) GameKeys.TakeSnapshot(k); Refresh(); }, 560, 30, Panel2);
        foreach (var group in keys.GroupBy(k => k.Group))
        {
            var g = group.Key;
            var open = !_closedGroups.Contains(g);
            var changed = group.Count(k => p.GameActionKeys.ContainsKey(k.Path));
            var clashes = group.Count(k => _conflicted.Contains("game:" + k.Path));
            Button(col, $"{(open ? "-" : "+")}  {g.ToUpperInvariant()}   " +
                        (clashes > 0 ? $"<color=#E5484D>{clashes} conflict{(clashes > 1 ? "s" : "")}</color>   " : "") +
                        (changed > 0 ? $"<color=#9AA3AD>{changed} changed</color>" : ""),
                () => { if (!_closedGroups.Remove(g)) _closedGroups.Add(g); Refresh(); }, 560, 32, Panel2);
            if (!open) continue;
            foreach (var k in group) GameKeyRow(col, p, k);
        }
    }

    private static void GameKeyRow(Transform col, Profile p, GameKey k)
    {
        var r = Row(col, 34);
        var path = k.Path;
        var bad = _conflicted.Contains("game:" + path);
        MarkRow(r, "game:" + path, "globalLeft");
        Label(r, bad ? $"<color=#E5484D>{k.Name}</color>" : k.Name, 15, Text, TextAlignmentOptions.Left, 30, 270);
        // The keys read from the game at this start (the mod's rebinds taken out); the saved snapshot as a fallback.
        var original = k.Keys;
        if (string.IsNullOrEmpty(original) && p.GameKeys.TryGetValue(path, out var saved) && saved != "(composite)") original = saved;
        if (k.CompositeOnly)
        {
            Label(r, "<color=#9AA3AD>several keys (change them in the game's Controls menu)</color>", 13, Dim, TextAlignmentOptions.Left, 30, 280);
            return;
        }
        // The queue modifier keeps its own profile setting (QueueModifier), as before.
        var queue = k.Action == "QueueOrder";
        var mine = queue ? (string.IsNullOrWhiteSpace(p.QueueModifier) ? null : p.QueueModifier)
                 : p.GameActionKeys.TryGetValue(path, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        string Show(string text) => string.IsNullOrEmpty(text) || text == GameActions.None ? "(none)" :
            string.Join(" / ", text.Split(" / ").Select(t => t.Contains('+') || Chord.Parse(t).Valid && !k.IsModifier ? Chord.Parse(t).ToString() : t));
        var shown = bad ? $"<color=#E5484D>{Show(mine ?? original)}</color>" : mine != null ? $"<color=#F2C26B>{Show(mine)}</color>" : Show(original);
        Button(r, shown, () => StartCapture($"{k.Name} ({k.Group})", k.IsModifier,
            (c, _) => Edit(pp =>
            {
                var text = k.IsModifier ? ModifierText(c) : c.Valid ? c.ToProfileString() : "";
                if (queue) pp.QueueModifier = text;
                else pp.GameActionKeys[path] = string.IsNullOrEmpty(text) ? GameActions.None : text; // Clear: no key; "Game key" gives it back
            })), 190, 30);
        if (mine != null) Button(r, "Game key", () => Edit(pp => { if (queue) pp.QueueModifier = ""; else pp.GameActionKeys.Remove(path); }), 90, 30);
    }

    private static void KeyRow(Transform parent, string label, string value, Action<Profile, string> set, string mod = null)
    {
        var r = Row(parent, 36);
        var target = mod == null ? null : "mod:BetterHotkeys/" + mod;
        var bad = target != null && _conflicted.Contains(target);
        if (target != null) MarkRow(r, target, "globalRight");
        Label(r, bad ? $"<color=#E5484D>{label}</color>" : label, 16, Text, TextAlignmentOptions.Left, 30, 260);
        var text = string.IsNullOrEmpty(value) ? "(unbound)" : Chord.Parse(value).ToString();
        Button(r, bad ? $"<color=#E5484D>{text}</color>" : text, () => StartCapture(label, false,
            (c, _) => Edit(pp => set(pp, c.Valid ? c.ToProfileString() : ""))), 200, 32);
        Button(r, "Clear", () => Edit(pp => set(pp, "")), 80, 32);
    }

    private static void ModRow(Transform parent, string label, string value, Action<Profile, string> set)
    {
        var r = Row(parent, 36);
        Label(r, label, 16, Text, TextAlignmentOptions.Left, 30, 260);
        Button(r, string.IsNullOrEmpty(value) ? "(game / off)" : value, () => StartCapture(label, true,
            (c, _) => Edit(pp => set(pp, ModifierText(c)))), 200, 32);
        Button(r, "Clear", () => Edit(pp => set(pp, "")), 80, 32);
    }

    // ---------- sprites ----------

    private static Dictionary<string, Sprite> _sprites;
    private static List<SpriteAtlas> _atlases;

    /// <summary>The first of the names that resolves to a sprite.</summary>
    private static Sprite Icon(params string[] names)
    {
        foreach (var n in names)
        {
            var s = Icon(n);
            if (s != null) return s;
        }
        return null;
    }

    private static Sprite Icon(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        string atlas = null;
        var cut = name.LastIndexOf("$$", StringComparison.Ordinal); // "UpgradeIconsAtlas$$Icon_Order_Retreat"
        if (cut >= 0) { atlas = name.Substring(0, cut); name = name.Substring(cut + 2); }
        _sprites ??= new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        if (_sprites.TryGetValue(name, out var s) && (s == null || !s.WasCollected)) return s;
        s = null;
        // The game's own icon cache (what the HUD's ImageBinding uses): loads the atlas even in the main menu.
        if (atlas != null)
            try { s = KingArt.Ui.Public.MVVM.ImageBinding.SpriteAtlasPool?.Retrieve(atlas)?.GetSprite(name); }
            catch (Exception e) { Plugin.Dbg($"Editor: atlas {atlas}: {e.Message}"); }
        if (s != null) { _sprites[name] = s; return s; }
        try
        {
            _atlases ??= Resources.FindObjectsOfTypeAll<SpriteAtlas>().Where(a => a != null).ToList();
            foreach (var a in _atlases)
            {
                if (a == null || a.WasCollected) continue;
                s = a.GetSprite(name);
                if (s != null) break;
            }
            if (s == null)
                foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
                    if (sp != null && string.Equals(sp.name, name, StringComparison.OrdinalIgnoreCase)) { s = sp; break; }
        }
        catch (Exception e) { Plugin.Dbg($"Editor: sprite {name}: {e.Message}"); }
        if (s == null) Plugin.Dbg($"Editor: no sprite named {name}{(atlas != null ? $" in {atlas}" : "")}.");
        _sprites[name] = s; // a miss is retried the next time the editor opens (atlases load later in battle)
        return s;
    }

    private static Sprite HudSprite(string name) => Icon(name);

    // ---------- uGUI helpers ----------

    private static Color Hex(string h, float a = 1f) =>
        new(Convert.ToInt32(h.Substring(0, 2), 16) / 255f, Convert.ToInt32(h.Substring(2, 2), 16) / 255f, Convert.ToInt32(h.Substring(4, 2), 16) / 255f, a);

    private static void Place(RectTransform r, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
    {
        r.anchorMin = aMin; r.anchorMax = aMax; r.offsetMin = oMin; r.offsetMax = oMax;
    }

    private static RectTransform Box(Transform parent, string name, Color color, Sprite sprite = null)
    {
        var go = new GameObject(name, Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = color;
        if (sprite != null) { img.sprite = sprite; img.type = sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple; img.preserveAspect = sprite.border == Vector4.zero; }
        return go.GetComponent<RectTransform>();
    }

    private static TextMeshProUGUI Label(Transform parent, string text, float size, Color color, TextAlignmentOptions align, float height = 0, float width = 0)
    {
        var go = new GameObject("Text", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<TextMeshProUGUI>();
        if (_font != null) t.font = _font;
        t.text = I18n.T(text); t.fontSize = size; t.color = color; t.alignment = align;
        t.enableWordWrapping = true;
        t.raycastTarget = false;
        if (height > 0 || width > 0)
        {
            var le = go.AddComponent<LayoutElement>();
            if (height > 0) le.preferredHeight = height;
            if (width > 0) le.preferredWidth = width;
        }
        return t;
    }

    private static Button Button(Transform parent, string text, Action click, float width, float height = 36, Color? color = null)
    {
        var r = Box(parent, "Button", color ?? Panel2);
        var b = r.gameObject.AddComponent<Button>();
        b.onClick.AddListener((UnityAction)(() =>
        {
            try { click(); } catch (Exception e) { Plugin.L.LogError($"Editor: {e}"); }
        }));
        var le = r.gameObject.AddComponent<LayoutElement>();
        le.preferredWidth = width; le.preferredHeight = height;
        r.sizeDelta = new Vector2(width, height);
        if (!string.IsNullOrEmpty(text))
        {
            var l = Label(r, text, 15, color == Gold ? Bg : Text, TextAlignmentOptions.Center);
            Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(6, 2), new Vector2(-6, -2));
        }
        return b;
    }

    private static void Toggle(Transform parent, string text, Action click) => Button(parent, text, click, 560, 34);

    private static Transform Row(Transform parent, float height)
    {
        var go = new GameObject("Row", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var h = go.AddComponent<HorizontalLayoutGroup>();
        h.spacing = 8; h.childForceExpandWidth = false; h.childForceExpandHeight = false;
        h.childControlWidth = true; h.childControlHeight = true;
        go.AddComponent<LayoutElement>().preferredHeight = height;
        return go.transform;
    }

    private static Transform Row(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
    {
        var t = Row(parent, oMax.y - oMin.y);
        Place(t.GetComponent<RectTransform>(), aMin, aMax, oMin, oMax);
        return t;
    }

    private static Transform Column(RectTransform parent)
    {
        var go = new GameObject("Column", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        Place(go.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(12, 12), new Vector2(-12, -12));
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.spacing = 6; v.childForceExpandHeight = false; v.childForceExpandWidth = true;
        v.childControlHeight = true; v.childControlWidth = true;
        v.childAlignment = TextAnchor.UpperLeft;
        return go.transform;
    }

    /// <summary>A scrolling area for freely placed content (At / HudBox coordinates from its top-left); call
    /// FitContent once it is drawn.</summary>
    private static RectTransform ScrollPane(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, string id)
    {
        var frame = Box(parent, "ScrollPane", Clear);
        Place(frame, aMin, aMax, oMin, oMax);
        var sr = frame.gameObject.AddComponent<ScrollRect>();
        var view = new GameObject("Viewport", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        view.transform.SetParent(frame, false);
        view.AddComponent<RectMask2D>();
        var vr = view.GetComponent<RectTransform>();
        Place(vr, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-14, 0));
        var content = new GameObject("Content", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        content.transform.SetParent(view.transform, false);
        var cr = content.GetComponent<RectTransform>();
        cr.anchorMin = new Vector2(0, 1); cr.anchorMax = new Vector2(1, 1); cr.pivot = new Vector2(0.5f, 1);
        cr.offsetMin = Vector2.zero; cr.offsetMax = Vector2.zero;
        sr.viewport = vr; sr.content = cr; sr.horizontal = false; sr.vertical = true;
        sr.scrollSensitivity = 30;
        sr.movementType = ScrollRect.MovementType.Clamped;
        _scrollViews[id] = cr;
        return cr;
    }

    /// <summary>Size a ScrollPane's content to what was drawn in it, and put back its scroll position.</summary>
    private static void FitContent(RectTransform content)
    {
        var bottom = 0f;
        for (var i = 0; i < content.childCount; i++)
        {
            var r = content.GetChild(i).GetComponent<RectTransform>();
            if (r != null) bottom = Math.Min(bottom, r.offsetMin.y);
        }
        content.sizeDelta = new Vector2(0, -bottom + 12);
        foreach (var (id, rt) in _scrollViews)
            if (rt == content && _scrollY.TryGetValue(id, out var y)) content.anchoredPosition = new Vector2(content.anchoredPosition.x, y);
    }

    /// <summary>A vertical scrolling list filling the given rect; returns the content transform.</summary>
    private static Transform Scroll(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, string id = null)
    {
        var frame = Box(parent, "Scroll", Panel);
        Place(frame, aMin, aMax, oMin, oMax);
        var sr = frame.gameObject.AddComponent<ScrollRect>();
        var view = new GameObject("Viewport", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        view.transform.SetParent(frame, false);
        view.AddComponent<RectMask2D>();
        var vr = view.GetComponent<RectTransform>();
        Place(vr, Vector2.zero, Vector2.one, new Vector2(8, 8), new Vector2(-8, -8));
        var content = new GameObject("Content", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        content.transform.SetParent(view.transform, false);
        var cr = content.GetComponent<RectTransform>();
        cr.anchorMin = new Vector2(0, 1); cr.anchorMax = new Vector2(1, 1); cr.pivot = new Vector2(0.5f, 1);
        cr.offsetMin = Vector2.zero; cr.offsetMax = Vector2.zero;
        var v = content.AddComponent<VerticalLayoutGroup>();
        v.spacing = 6; v.childForceExpandHeight = false; v.childForceExpandWidth = true;
        v.childControlHeight = true; v.childControlWidth = true;
        content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        sr.viewport = vr; sr.content = cr; sr.horizontal = false; sr.vertical = true;
        sr.scrollSensitivity = 30;
        sr.movementType = ScrollRect.MovementType.Clamped;
        if (id != null)
        {
            _scrollViews[id] = cr;
            if (_scrollY.TryGetValue(id, out var y)) cr.anchoredPosition = new Vector2(cr.anchoredPosition.x, y);
        }
        return content.transform;
    }
    // ---------- Buildings tab ----------
    private static void BuildingTopSummary(Transform col, CatalogUnit b)
    {
        if (b == null) return;
        var role = string.IsNullOrWhiteSpace(b.Role) ? "Structure" : b.Role;
        var faction = Pretty(b.Faction ?? "");
        var prodCount = b.Production?.Count ?? 0;
        var isResNode = !string.IsNullOrEmpty(b.Name) &&
            (b.Name.IndexOf("Power Node", StringComparison.OrdinalIgnoreCase) >= 0 ||
             b.Name.IndexOf("Requisition Point", StringComparison.OrdinalIgnoreCase) >= 0);
        var upgCount = isResNode ? UpgradePlaces(b).Count : (b.Upgrades?.Count ?? 0);

        var lines = new List<string>
        {
            $"<color=#E0BF63>{role}</color>  ·  {faction}  ·  {prodCount} prod · {upgCount} upgrades/research"
        };

        if (!string.IsNullOrWhiteSpace(b.Description))
        {
            var cleanDesc = System.Text.RegularExpressions.Regex.Replace(b.Description, "</?indent[^>]*>", "").Trim();
            if (!string.IsNullOrEmpty(cleanDesc)) lines.Add(cleanDesc);
        }

        var tip = Tooltips.For("unit", b.Id.Split('~')[0]);
        if (tip != null)
        {
            var statLines = new List<string>();
            foreach (var sec in tip.Stats)
            {
                foreach (var l in sec.Lines)
                {
                    if (!string.IsNullOrWhiteSpace(l) && !statLines.Contains(l))
                        statLines.Add(l);
                }
            }

            var detailHits = new List<string>();
            foreach (var d in tip.Details)
            {
                if (string.IsNullOrWhiteSpace(d.name) || string.IsNullOrWhiteSpace(d.value)) continue;
                var n = d.name;
                if (n.IndexOf("radius", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("build time", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("build cost", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("vision", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("health", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("armor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("damage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("dpm", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var item = $"{n}: <color=#F2C26B>{d.value}</color>";
                    if (!detailHits.Contains(item)) detailHits.Add(item);
                }
            }

            if (statLines.Count > 0)
                lines.Add($"<color=#F0E6D0>Stats</color>\n{string.Join("\n", statLines.Take(8))}");
            if (detailHits.Count > 0)
                lines.Add($"<color=#F0E6D0>Timing, Radius & Combat</color>\n{string.Join("\n", detailHits.Take(10))}");
        }

        Label(col, string.Join("\n", lines), 13, Text, TextAlignmentOptions.TopLeft, 0, Math.Max(200f, InspW - 32f));
    }
    private static void BuildBuildings()
    {
        var p = Engine.Profile;
        var buildings = UnitCatalog.All().Where(u => u.IsBuilding).ToList();
        var left = Scroll(_body, new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0), new Vector2(300, 0), "buildings");
        if (buildings.Count == 0)
        {
            Label(left, "The game's building data isn't loaded yet.", 16, Dim, TextAlignmentOptions.Left, 30);
            return;
        }

        var shown = UnitCatalog.Get(_unit);
        if (shown != null && shown.IsBuilding && !_factionsSeeded) { _factionsSeeded = true; _openFactions.Add(shown.Faction); }

        foreach (var group in buildings.GroupBy(u => u.Faction))
        {
            var faction = group.Key;
            var open = _openFactions.Contains(faction);
            Button(left, $"{(open ? "-" : "+")}   {Pretty(faction).ToUpperInvariant()} <color=#9AA3AD>{group.Count()}</color>", () =>
            {
                if (!_openFactions.Remove(faction)) _openFactions.Add(faction);
                Refresh();
            }, 34);
            if (!open) continue;

            foreach (var bldg in group)
            {
                var id = bldg.Id;
                UnitRow(left, bldg, id == shown?.Id, () => { _unit = id; _slot = null; Refresh(); });
            }
        }

        _badKeys.Clear();
        _cardConflicts.Clear();
        if (shown == null || !shown.IsBuilding)
        {
            Label(_body, "Pick a building in the list (or select one in game) to view or edit its hotkeys.", 20, Dim, TextAlignmentOptions.Center);
            return;
        }

        _unit = shown.Id;
        var entries = CardOfUnit();
        ComputeConflicts(shown, entries, p);

        var centre = ScrollPane(_body, new Vector2(0, 0), new Vector2(1, 1), new Vector2(316, 0), new Vector2(-InspW - 16, 0), "bldg_centre:" + shown.Id);
        const float headH = 118;
        const float cardH = 140;
        var uc = Box(centre, "UnitCard", new Color(0.06f, 0.06f, 0.06f, 1));
        Place(uc.GetComponent<RectTransform>(), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -headH - 6), new Vector2(800 * S, -6));
        BuildCard(uc.GetComponent<RectTransform>(), shown, entries, p);

        var planGo = new GameObject("Plan", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        planGo.transform.SetParent(centre, false);
        var plan = planGo.GetComponent<RectTransform>();
        plan.anchorMin = new Vector2(0, 1); plan.anchorMax = new Vector2(0, 1); plan.pivot = new Vector2(0, 1);
        plan.anchoredPosition = new Vector2(0, -headH - 6 - cardH * S - 8);
        plan.sizeDelta = new Vector2(800 * S, 0);
        BuildingPanels(plan, shown, p);

        var planBottom = 0f;
        foreach (var r in plan.GetComponentsInChildren<RectTransform>())
            if (r != plan) planBottom = Math.Min(planBottom, plan.InverseTransformPoint(r.TransformPoint(new Vector3(r.rect.xMin, r.rect.yMin, 0))).y);
        plan.sizeDelta = new Vector2(800 * S, -planBottom);
        FitContent(centre);

        var right = Box(_body, "Inspector", Panel);
        Place(right, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-InspW, 0), Vector2.zero);
        var col = Scroll(right, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, "inspector:" + _unit + "/" + _slot);
        _tipBox = null;
        _panelRows.Clear(); _panelBoxes.Clear();

        Label(col, shown.Name ?? shown.Id, 20, GoldLight, TextAlignmentOptions.Left, 28, Math.Max(200f, InspW - 32f));
        BuildingTopSummary(col, shown);

        if (_slot != null && _slot.Contains(':') && BuildSlotInspector(col, shown, p))
        {
            SlotTooltip(col, shown, p);
            CloseTipBox();
            return;
        }
        var entry = entries.FirstOrDefault(x => x.Slot == _slot);
        if (entry != null)
        {
            var head = Row(col, 62);
            Label(head, $"<size=12><color=#9AA3AD>{entry.Slot}</color></size>\n{entry.Name ?? entry.OrderId}", 18, GoldLight, TextAlignmentOptions.Left, 58, 520);
            var (curKey, _) = entry.Command != null ? CommandKey(entry, p) : Resolve(p, entry);
            var capLabel = $"{shown.Name} · {entry.Name ?? entry.OrderId}";
            Button(col, $"Rebind ({(curKey.Valid ? curKey.ToShortString() : "unbound")})", () =>
            {
                StartCapture(capLabel, false, (ch, _) =>
                {
                    if (entry.Command != null)
                        Edit(pp => { if (ch.Valid) pp.GameActionKeys[entry.Command] = ch.ToProfileString(); else pp.GameActionKeys.Remove(entry.Command); });
                    else
                        Edit(pp => SetUnitKey(pp, shown.Id, entry.OrderId, ch));
                });
            }, 260, 34);
            SlotTooltip(col, shown, p);
            CloseTipBox();
            return;
        }

        ConflictBox(col);
        Label(col, "Click a button or panel slot to change its hotkey.", 15, Dim, TextAlignmentOptions.Left, 28, Math.Max(200f, InspW - 32f));
        CloseTipBox();
    }
    // ---------- Built-in Keyboard Layout tab ----------

    private static void BuildKeyboard()
    {
        var scroll = Scroll(_body, new Vector2(0, 0), new Vector2(1, 1), new Vector2(8, 8), new Vector2(-8, -8), "keyboard");
        var p = Engine.Profile;
        var items = new List<(string label, Chord chord, bool overridden)>();

        if (p?.GameActionKeys != null)
        {
            foreach (var kv in p.GameActionKeys)
            {
                if (string.IsNullOrWhiteSpace(kv.Value) || kv.Value == GameActions.None) continue;
                items.Add((kv.Key, Chord.Parse(kv.Value), true));
            }
        }

        var grid = KeyboardLayoutView.BuildGrid(items);
        Label(scroll, "Keyboard Layout View (gold = overridden, red = conflict)", 17, GoldLight, TextAlignmentOptions.Left, 26);

        foreach (var rowCells in grid)
        {
            var r = Row(scroll, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 0), new Vector2(0, -44));
            foreach (var cell in rowCells)
            {
                var summaryText = cell.BoundActions.Count > 0 ? $"{cell.KeyLabel} ({cell.BoundActions.Count})" : cell.KeyLabel;
                var capCell = cell;
                Button(r, summaryText, () =>
                {
                    if (capCell.BoundActions.Count > 0)
                        Plugin.L.LogInfo($"Key [{capCell.KeyLabel}]: {string.Join(" | ", capCell.BoundActions)}");
                }, 96);
            }
        }
    }
}