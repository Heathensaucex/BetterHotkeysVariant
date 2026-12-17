// Drives one run: main menu -> start the arena match -> wait for the battle -> run the steps -> write results
// -> quit. Steps are C# iterators advanced once per frame (yield null = next frame, yield float = seconds).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using KingArt.BattleLib;
using KingArt.BattleLib.Control;
using KingArt.BattleLib.Control.Actions;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.GameCore.ApplicationState;
using UnityEngine;
using Object = UnityEngine.Object;
using UnityEngine.InputSystem;

namespace BetterHotkeys.Tests;

public class StepResult
{
    public int Index { get; set; }
    public string Do { get; set; }
    public string Label { get; set; }
    /// <summary>null for actions, true/false for checks.</summary>
    public bool? Passed { get; set; }
    public string Expected { get; set; }
    public string Observed { get; set; }
    public string Message { get; set; }
    public double StartedAt { get; set; }
    public double Seconds { get; set; }
}

public class Snapshot
{
    public double Time;
    public List<int> Selection = new();
    public Dictionary<int, string> Units = new();
    public Dictionary<int, List<(string id, bool auto)>> Abilities = new();
    public Dictionary<int, List<Probes.UpgradeSlotView>> Upgrades = new();
    public Dictionary<string, float> Resources = new();
    public int LogIndex;

    public static Snapshot Take()
    {
        var s = new Snapshot { Time = Runner.Now, LogIndex = TestPlugin.LogLines.Count };
        s.Selection = Probes.SelectedMainFirst();
        foreach (var e in s.Selection)
        {
            s.Units[e] = Probes.Id(e);
            s.Abilities[e] = Probes.Abilities(e, "");
            s.Upgrades[e] = Probes.UpgradeSlots(e);
        }
        foreach (var r in new[] { "Requisition", "Power" }) s.Resources[r] = Probes.Resource(r);
        return s;
    }
}

/// <summary>The Runner's frame callback when BepInEx loads the plugin (the test host calls Runner.Update itself).</summary>
public class RunnerBehaviour : MonoBehaviour
{
    private Runner _runner;
    private void Update() => (_runner ??= new Runner()).Update();
}

public class Runner
{
    private enum Phase { Idle, Menu, ToMenu, Starting, Loading, Settle, Tests, Quitting }
    private Phase _phase = Phase.Idle;
    private double _phaseSince, _menuSeen = -1;
    private IEnumerator<object> _current;
    private double _waitUntil;
    private int _testIndex = -1, _stepIndex = -1;
    private double _testStarted, _requestStarted;
    private readonly Dictionary<string, Snapshot> _snapshots = new();
    private Snapshot _lastPress;
    private ApplicationState? _lastState;
    private double _nextPoll, _nextHeartbeat, _nextIisPress, _releaseSpaceAt;
    private string _lastRequestId;
    private bool _missionRunning;
    // Input System overrides this harness applied to the game's own actions (not the mod's). Restored between
    // tests so one spec's native-binding setup cannot leak into the next.
    private static readonly List<(InputAction action, int index, string original)> NativeUndo = new();

    public static RunRequest Request;
    public static RunSpec Test;
    public static double Now => Time.realtimeSinceStartupAsDouble;

    private void SetPhase(Phase p)
    {
        // Tests read and write their own profile folder; idle, the game is the player's again (their profile,
        // saved where it belongs when they edit it in the editor).
        TestPlugin.TestFolder(p != Phase.Idle);
        _phase = p;
        _phaseSince = Now;
        TestPlugin.L.LogInfo($"Phase: {p} at {Now:0.0}s.");
        Results.Phase = p.ToString();
        Heartbeat(true);
    }

    private void Heartbeat(bool now = false)
    {
        if (!now && Now < _nextHeartbeat) return;
        _nextHeartbeat = Now + 2;
        TestPlugin.WriteStatus(_phase.ToString(), Request?.Id);
    }

    /// <summary>Waiting for a request: the test host may swap in a new build now.</summary>
    public bool IsIdle => _phase == Phase.Idle;

    public void Update()
    {
        try
        {
            Heartbeat();
            var st = MatchStarter.AppState();
            if (st != _lastState) { TestPlugin.L.LogInfo($"Application state: {_lastState} -> {st} at {Now:0.0}s."); _lastState = st; }
            SkipStartupScreen(st);
            if (_phase != Phase.Idle && _phase != Phase.Quitting && Request != null && Now - _requestStarted > Request.TimeoutSeconds)
            {
                Results.Error($"Request timed out after {Request.TimeoutSeconds}s in phase {_phase} (test {_testIndex}, step {_stepIndex}).");
                EndRequest();
                return;
            }
            switch (_phase)
            {
                case Phase.Idle: Idle(); break;
                case Phase.ToMenu: ToMenu(st); break;
                case Phase.Menu: Menu(st); break;
                case Phase.Starting: Starting(st); break;
                case Phase.Loading: Loading(st); break;
                case Phase.Settle:
                    if (Now - _phaseSince >= (Request.Tests.FirstOrDefault()?.BattleSettleSeconds ?? 6) && Now >= _nextSettleTry)
                    {
                        // The battle's system actors can lag behind the Ingame state (seen on a second mission in one game).
                        try { Probes.OwnUnitCounts(); }
                        catch (Exception e)
                        {
                            if (Now - _phaseSince > 90) throw;
                            TestPlugin.L.LogInfo($"Battle not ready yet ({e.GetType().Name}); waiting.");
                            _nextSettleTry = Now + 1;
                            break;
                        }
                        Results.Info["unitsAtStart"] = string.Join(", ", Probes.OwnUnitCounts().Select(kv => $"{kv.Value}x {kv.Key}"));
                        Results.Info["resourcesAtStart"] = $"req {Probes.Resource("Requisition")}, power {Probes.Resource("Power")}, " +
                                                           $"can gather {Probes.CanGather()}";
                        try
                        {
                            var lm = MatchStarter.LoadingManager();
                            var bp = lm?.CurrentBattlePlanConfig;
                            Results.Info["currentBattlePlan"] = bp == null ? "null" :
                                $"{bp.Identifier}, {bp.Data?.InstantActions?.Count} instant actions, patched {Arena.IsPatched(bp)}";
                            Results.Info["currentScenarioPatched"] = Arena.IsPatched(lm?.CurrentScenarioConfig).ToString();
                        }
                        catch (Exception e) { Results.Info["currentBattlePlan"] = "error " + e.Message; }
                        Results.Info["builders"] = Probes.BuilderReport();
                        Results.Info["modServices"] = $"Selection {(GameState.Selection != null)}, BattleManager {(GameState.BattleManager != null)}, " +
                                                      $"EntityService {(GameState.EntityService != null)}, Game {(GameState.Game != null)}";
                        SetPhase(Phase.Tests);
                    }
                    break;
                case Phase.Tests: Tests(); break;
            }
        }
        catch (Exception e)
        {
            Results.Error($"Runner crashed in phase {_phase}: {e}");
            EndRequest();
        }
    }

    /// <summary>The start-up "press any key" screen waits about two minutes on its own: press Space to go on.</summary>
    private void SkipStartupScreen(ApplicationState? st)
    {
        if (st == ApplicationState.IIS && Now > 8 && Now >= _nextIisPress)
        {
            _nextIisPress = Now + 6;
            TestPlugin.L.LogInfo("Start-up screen: pressing Space.");
            KeyInjector.Press(Key.Space);
            _releaseSpaceAt = Now + 0.2;
        }
        if (_releaseSpaceAt > 0 && Now >= _releaseSpaceAt) { _releaseSpaceAt = 0; KeyInjector.Release(Key.Space); }
    }

    /// <summary>Waiting for a run request (a new id in run.json).</summary>
    private void Idle()
    {
        if (Now < _nextPoll) return;
        _nextPoll = Now + 1;
        if (!System.IO.File.Exists(TestPlugin.RequestPath)) return;
        RunRequest req;
        try { req = RunRequest.Load(TestPlugin.RequestPath); }
        catch (Exception e) { TestPlugin.L.LogWarning($"Unreadable run request ({e.Message}); waiting."); return; }
        if (req == null || req.Id == _lastRequestId) return;
        _lastRequestId = req.Id;
        Request = req;
        _requestStarted = Now;
        Results.Clear();
        TestPlugin.L.LogInfo($"Run request {req.Id}: {(req.Quit ? "quit" : $"{req.Tests.Count} test(s): {string.Join(", ", req.Tests.Select(t => t.Name))}")}, keep alive {req.KeepAlive}.");
        if (req.Quit) { Quit(); return; }
        if (req.Tests.Count == 0) { Results.Error("No tests in the request."); EndRequest(); return; }
        Arena.Current = req.MergedArena();
        Arena.Scenario = req.Scenario;
        Arena.Generation++;
        Arena.Notes.Clear();
        _testIndex = -1;
        // A runner loaded by the test host into a running game finds the previous build's mission still there.
        if (!_missionRunning && MatchStarter.AppState() == ApplicationState.Ingame) _missionRunning = true;
        // Every request gets a fresh mission (tests change the units: upgrades, groups, auto-cast...).
        SetPhase(_missionRunning ? Phase.ToMenu : Phase.Menu);
        if (_missionRunning)
        {
            TestPlugin.L.LogInfo("Leaving the current mission for a fresh one.");
            _oldBattle = KingArt.BattleLib.Battle.Instance?.Pointer ?? IntPtr.Zero;
            KingArt.Application.ApplicationDebugCommandProvider.BacKToMainMenu();
            _missionRunning = false;
        }
    }

    private void ToMenu(ApplicationState? st)
    {
        if (st == ApplicationState.MainMenu) { SetPhase(Phase.Menu); return; }
        if (Now - _phaseSince > 120) { Results.Error($"Not back in the main menu after 120s (state {st})."); EndRequest(); }
    }

    private void Menu(ApplicationState? st)
    {
        var inMenu = st == ApplicationState.MainMenu;
        if (!inMenu) { _menuSeen = -1; return; }
        if (_menuSeen < 0) _menuSeen = Now;
        if (Now - _menuSeen < (Request.Tests[0].MenuSettleSeconds)) return;
        _menuSeen = -1;
        SetPhase(Phase.Starting);
        var err = MatchStarter.Start(Request);
        if (err != null) { Results.Error("Start failed: " + err); EndRequest(); }
    }

    private void Starting(ApplicationState? st)
    {
        var t = MatchStarter.StartTask;
        if (t != null && t.IsFaulted)
        {
            Results.Error("StartSingleplayerScenario failed: " + t.Exception?.ToString());
            EndRequest();
            return;
        }
        if (st == ApplicationState.Loading || st == ApplicationState.Ingame) { SetPhase(Phase.Loading); return; }
        if (Now - _phaseSince > 60) { Results.Error($"The match didn't start loading within 60s (state {st})."); EndRequest(); }
    }

    private double _nextSettleTry;
    private IntPtr _oldBattle;

    private void Loading(ApplicationState? st)
    {
        var battle = KingArt.BattleLib.Battle.Instance;
        var fresh = battle != null && battle.Pointer != _oldBattle;
        if (st == ApplicationState.Ingame && fresh && Probes.BattleReady)
        {
            _missionRunning = true;
            SetPhase(Phase.Settle);
            return;
        }
        if (st == ApplicationState.MainMenu && Now - _phaseSince > 10) { Results.Error("Back in the main menu while loading the match."); EndRequest(); return; }
        if (Now - _phaseSince > 300) { Results.Error($"The battle wasn't ready 300s after loading began (state {st}, ready {Probes.BattleReady})."); EndRequest(); }
    }

    private void StartTest()
    {
        Test = Request.Tests[_testIndex];
        _stepIndex = -1;
        _current = null;
        _snapshots.Clear();
        _lastPress = null;
        _testStarted = Now;
        KeyInjector.ReleaseAll();
        RestoreNativeGameKeys();
        Results.BeginTest(Test);
        TestPlugin.UseProfile(Test.Profile);
        try { Probes.Selection?.ClearSelection(false); } catch { }
        TestPlugin.L.LogInfo($"=== Test {Test.Name} ({_testIndex + 1}/{Request.Tests.Count}) ===");
    }

    private int _unpause; // 0 none, 1 Escape down, 2 released

    private void Tests()
    {
        if (_testIndex < 0) { _testIndex = 0; StartTest(); }
        if (Now < _waitUntil) return;
        // A test that ended with the game's pause menu open (an Escape with nothing to cancel) must not take
        // the next tests down with it: close the menu before a test starts.
        if (_stepIndex < 0 && (_unpause > 0 || MatchStarter.AppState().ToString() == "Paused"))
        {
            if (_unpause == 0) { TestPlugin.L.LogWarning("Game paused before a test: closing the pause menu (Escape)."); KeyInjector.Press(Key.Escape); _unpause = 1; _waitUntil = Now + 0.15f; return; }
            if (_unpause == 1) { KeyInjector.ReleaseAll(); _unpause = 2; _waitUntil = Now + 1f; return; }
            _unpause = 0;
        }
        while (true)
        {
            if (Now - _testStarted > Test.TimeoutSeconds)
            {
                Results.TestError($"test timed out after {Test.TimeoutSeconds}s at step {_stepIndex}");
                _current = null;
                _stepIndex = Test.Steps.Count;
            }
            if (_current == null)
            {
                _stepIndex++;
                if (_stepIndex >= Test.Steps.Count)
                {
                    Results.EndTest();
                    _testIndex++;
                    if (_testIndex >= Request.Tests.Count) { EndRequest(); return; }
                    StartTest();
                    return; // next test next frame
                }
                _current = Run(_stepIndex, Test.Steps[_stepIndex]);
            }
            bool more;
            try { more = _current.MoveNext(); }
            catch (Exception e)
            {
                Results.Current.Passed ??= false;
                Results.Current.Message = "exception: " + e.Message;
                TestPlugin.L.LogError(e);
                more = false;
            }
            if (!more)
            {
                Results.Current.Seconds = Math.Round(Now - Results.Current.StartedAt, 2);
                Results.Log(Results.Current);
                _current = null;
                if (Results.Current.Passed == false && B(Test.Steps[_stepIndex], "setup") == true)
                {
                    // A failed setup step: the arena can't host this test. Not a mod result: stop the test here.
                    Results.SetupFailed($"step {_stepIndex} {Results.Current.Label}: expected {Results.Current.Expected}, observed {Results.Current.Observed}");
                    _stepIndex = Test.Steps.Count - 1;
                }
                continue; // next step in the same frame
            }
            if (_current.Current is float f) _waitUntil = Now + f;
            else if (_current.Current is double d) _waitUntil = Now + d;
            return; // null: next frame
        }
    }

    private void EndRequest()
    {
        try { KeyInjector.ReleaseAll(); } catch { }
        try { RestoreNativeGameKeys(); } catch { }
        if (Results.CurrentTest != null) Results.EndTest();
        Results.Write(Request);
        _current = null;
        _testIndex = -1;
        if (Request != null && !Request.KeepAlive) { Quit(); return; }
        SetPhase(Phase.Idle);
        TestPlugin.L.LogInfo("Waiting for the next run request (run.json with a new id).");
    }

    private void Quit()
    {
        SetPhase(Phase.Quitting);
        TestPlugin.L.LogInfo("Quitting the game.");
        try { MatchStarter.LoadingManager()?.ExitGame(); }
        catch (Exception e) { TestPlugin.L.LogWarning($"ExitGame failed ({e.Message}); Application.Quit."); }
        Application.Quit();
    }

    // ---------- steps ----------

    private static string S(JsonElement e, string name, string def = null) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : def;
    private static double N(JsonElement e, string name, double def) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
    private static double? Nn(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static bool? B(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;
    private static List<float> Floats(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetSingle()).ToList() : null;

    private static List<string> L(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.ToString()).ToList() : new List<string>();

    private IEnumerator<object> Run(int index, JsonElement step)
    {
        var kind = S(step, "do", "?");
        Results.Current = new StepResult { Index = index, Do = kind, Label = S(step, "label", ""), StartedAt = Math.Round(Now, 2) };
        var r = Results.Current;
        switch (kind)
        {
            case "wait":
                yield return (float)N(step, "seconds", 1);
                break;

            case "note":
                r.Message = S(step, "text", "");
                break;

            case "select":
            {
                var unit = S(step, "unit", "");
                var count = (int)N(step, "count", 1);
                var skip = (int)N(step, "skip", 0);
                // "type": "Structure" selects buildings; "anywhere": true ignores the test's spot.
                var type = Enum.TryParse<EntityType>(S(step, "type", "Unit"), true, out var et) ? et : EntityType.Unit;
                var all = Probes.Own(unit, B(step, "anywhere") == true ? null : Test.Spot, type);
                var ids = count < 0 ? all.Skip(skip).ToList() : all.Skip(skip).Take(count).ToList();
                Probes.Select(ids);
                r.Observed = $"{ids.Count} of {all.Count} '{unit}': {string.Join(", ", ids.Select(i => $"#{i} {Probes.Id(i)}"))}";
                if (ids.Count < Math.Max(count, 0)) { r.Passed = false; r.Message = "not enough units to select"; }
                yield return 0.5f; // let the HUD build the card
                r.Observed += $"; selected now {Probes.Selected().Count}, main #{Probes.Selection.MainSelection}";
                break;
            }

            case "cursor":
            {
                // Moves the game's mouse pointer (an Input System state event, like a real mouse; the desktop pointer
                // isn't touched): "world": [x, y] battlefield coordinates, or "screen": [fx, fy] fractions of the screen
                // (0,0 bottom-left).
                var world = Floats(step, "world");
                var screen = Floats(step, "screen");
                Vector2 px;
                if (world != null && world.Count >= 2)
                {
                    var floor = Assets.Code.BattleUtil.BattlefieldUtilExtension.GetFloorPosition(new Vectrics.Vector2D(world[0], world[1]));
                    // Point the camera at the test's spot first (the game's own camera focus), so the point is on screen.
                    if (B(step, "focus") != false && Test.Spot != null && Test.Spot.Count >= 2)
                    {
                        var centre = Assets.Code.BattleUtil.BattlefieldUtilExtension.GetFloorPosition(new Vectrics.Vector2D(Test.Spot[0], Test.Spot[1]));
                        try { Object.FindObjectOfType<KingArt.Cameras.RTS.RTSCamera>()?.FocusOnPosition(centre, true); }
                        catch (Exception e) { TestPlugin.L.LogWarning($"Camera focus: {e.Message}"); }
                        yield return 0.5f;
                    }
                    var sp = Camera.main.WorldToScreenPoint(floor);
                    px = new Vector2(sp.x, sp.y);
                    r.Expected = $"world ({world[0]}, {world[1]}) = floor {floor} = screen {px}";
                    if (sp.z < 0 || px.x < 0 || px.y < 0 || px.x > Screen.width || px.y > Screen.height) { r.Passed = false; r.Message = "off screen"; }
                }
                else if (screen != null && screen.Count >= 2)
                {
                    px = new Vector2(screen[0] * Screen.width, screen[1] * Screen.height);
                    r.Expected = $"screen {px}";
                }
                else { r.Passed = false; r.Message = "cursor needs world or screen"; break; }
                KeyInjector.MoveMouse(px);
                yield return null;
                yield return null;
                r.Observed = $"mouse at {Mouse.current?.position.ReadValue()}";
                // "button": "down" / "up": press or release the left button there (a drag: down, move, up).
                var button = S(step, "button", null);
                if (button == "down" || button == "up")
                {
                    KeyInjector.MouseButton(button == "down");
                    for (var i = 0; i < 3; i++) yield return null;
                    r.Observed += $", left button {button}";
                }
                // "click": true: then a left click there, like the player's hand (press, a few frames, release).
                if (B(step, "click") == true)
                {
                    KeyInjector.MouseButton(true);
                    for (var i = 0; i < 4; i++) yield return null;
                    KeyInjector.MouseButton(false);
                    yield return null;
                    r.Observed += ", left-clicked";
                }
                yield return (float)N(step, "after", 0.3);
                break;
            }

            case "snapshot":
                _snapshots[S(step, "name", "default")] = Snapshot.Take();
                r.Observed = S(step, "name", "default");
                break;

            case "profileFile":
            {
                // Writes profile.json on disk (the test profile with these changes), as a player editing the file
                // would; the mod's live reload must pick it up. The launcher restores the player's file afterwards.
                if (step.TryGetProperty("set", out var fset)) TestPlugin.WriteProfileFile(fset);
                r.Message = "profile.json written";
                break;
            }

            case "profile":
            {
                if (step.TryGetProperty("set", out var set)) TestPlugin.MergeProfile(set);
                r.Message = "profile changed in memory";
                break;
            }

            case "nativeGameAction":
            {
                // Rebinds one of the game's own input actions directly, without the mod's profile: the equivalent
                // of the player changing it in the game's Controls menu before a mod key is chosen. Kept out of
                // profile.json and restored before the next test and at the end of the run.
                r.Observed = SetNativeGameKey(S(step, "action", ""), S(step, "keys", ""));
                yield return (float)N(step, "after", 0.5);
                break;
            }

            case "alternativeExecute":
            {
                // Calls the selected HUD ability button's own right-click handler (AlternativeExecute), the same
                // game method a player's right-click reaches. Used to test manual auto-cast toggles.
                var ability = S(step, "ability", "");
                string done = null;
                foreach (var b in GameState.Buttons)
                {
                    if (!b.Alive || b.Ability == null || GameState.Selection == null || !GameState.Selection.IsSelected(b.EntityId)) continue;
                    if (!string.Equals(b.Ability.Identifier, ability, StringComparison.OrdinalIgnoreCase)) continue;
                    switch (b)
                    {
                        case UnitSkillButton ub: ub.Vm.AlternativeExecute(); done = $"#{b.EntityId} card"; break;
                        case AbilityUpgradeButton ab: ab.Vm.AlternativeExecute(); done = $"#{b.EntityId} upgrade-ability"; break;
                        case WargearButton wb: wb.Vm.AlternativeExecute(); done = $"#{b.EntityId} wargear"; break;
                    }
                    if (done != null) break;
                }
                r.Observed = done ?? $"no selected button for {ability}";
                if (done == null) { r.Passed = false; r.Message = "no right-clickable button"; }
                yield return (float)N(step, "after", 0.3);
                break;
            }

            case "press":
            case "pressAbility":
            {
                // "keys": a chord in the profile's format ("Alt+A": layout characters or Unity key names, parsed by the
                // mod's own Chord.Parse), or {ability-id} tokens; "pressAbility": the key the mod's card has for that
                // ability right now, plus "modifiers".
                var chord = kind == "pressAbility" ? $"{S(step, "modifiers", "")}{(string.IsNullOrEmpty(S(step, "modifiers", "")) ? "" : "+")}{{{S(step, "pressAbility", "")}}}" : S(step, "keys", "");
                var keys = ParseKeys(chord, out var why);
                if (keys == null) { r.Passed = false; r.Message = $"keys '{chord}': {why}"; break; }
                var hold = (int)N(step, "holdFrames", 4);
                var repeat = (int)N(step, "repeat", 1);
                _lastPress = Snapshot.Take();
                _snapshots["press"] = _lastPress;
                var physical = string.Join("+", keys);
                TestPlugin.L.LogInfo($"Pressing {chord} -> physical (US-position) keys/buttons {physical}.");
                for (var n = 0; n < repeat; n++)
                {
                    // Modifiers first, then the key, hold, release in reverse order (like a hand).
                    foreach (var k in keys.Take(keys.Count - 1)) { KeyInjector.Press(k); yield return null; }
                    KeyInjector.Press(keys[^1]);
                    for (var i = 0; i < hold; i++) yield return null;
                    KeyInjector.Release(keys[^1]);
                    yield return null;
                    foreach (var k in keys.Take(keys.Count - 1).Reverse()) { KeyInjector.Release(k); yield return null; }
                    if (n + 1 < repeat) yield return (float)N(step, "interval", 0.3);
                }
                r.Observed = $"pressed {chord} = physical {physical}{(repeat > 1 ? $" x{repeat}" : "")} with {Probes.Selected().Count} selected";
                yield return (float)N(step, "after", 0.5);
                break;
            }

            case "keyDown":
            case "keyUp":
            {
                var chord = S(step, "keys", "");
                var keys = ParseKeys(chord, out var why);
                if (keys == null) { r.Passed = false; r.Message = $"keys '{chord}': {why}"; break; }
                foreach (var k in keys) { if (kind == "keyDown") KeyInjector.Press(k); else KeyInjector.Release(k); }
                yield return null;
                var frames = (int)N(step, "frames", 2);
                for (var i = 0; i < frames; i++) yield return null;
                r.Observed = $"{kind} {chord} = physical {string.Join("+", keys)}";
                break;
            }

            case "move":
            {
                // Test arena: a real player move request (the same Battle.RequestMove path the HUD uses), so the
                // mod's manual-order hook is exercised. The unit must be selected first, like a right-click.
                var ids = Probes.Own(S(step, "unit", ""), Test.Spot, EntityType.Unit);
                if (ids.Count == 0) { r.Passed = false; r.Message = "no unit in the spot"; break; }
                if (!step.TryGetProperty("to", out var to) || to.GetArrayLength() < 2) { r.Passed = false; r.Message = "missing to [x,y]"; break; }
                var x = to[0].GetSingle(); var y = to[1].GetSingle();
                Probes.Select(ids);
                var pos = Probes.Position(ids[0]);
                var dir = pos.HasValue ? new Vectrics.Vector2D(x - pos.Value.x, y - pos.Value.y) : new Vectrics.Vector2D(0, 0);
                var battle = KingArt.BattleLib.Battle.Instance;
                if (battle == null) { r.Passed = false; r.Message = "no battle"; break; }
                battle.RequestMove(new Vectrics.Vector2D(x, y), dir, -1, B(step, "queued") == true);
                r.Passed = true;
                r.Observed = $"{ids.Count} unit(s) -> ({x}, {y})";
                yield return 0.2f;
                break;
            }

            case "setResource":
            {
                // Runtime resources for this test (local test arena only): the game's own resource debug commands.
                var type = S(step, "type", "Requisition");
                var amount = (float)N(step, "amount", 0);
                var game = GameState.Game;
                if (game == null) { r.Passed = false; r.Message = "no Game object"; break; }
                var t = Enum.Parse<KingArt.BattleLib.Resources.ResourceType>(type, true);
                var before = Probes.Resource(type);
                if (amount > before) game.AddResource(t, amount - before);
                else if (amount < before) game.RemoveResource(t, before - amount);
                var until = Now + 5;
                var tol = (float)N(step, "tolerance", 0.01); // income can tick in between
                while (Math.Abs(Probes.Resource(type) - amount) > tol && Now < until) yield return 0.1f;
                var after = Probes.Resource(type);
                r.Passed = Math.Abs(after - amount) <= tol;
                r.Expected = $"{type} {Fmt(amount)}";
                r.Observed = $"{type} {Fmt(before)} -> {Fmt(after)}";
                break;
            }

            case "spawnStructure":
            {
                // Finished structures during the battle (local test arena only): the game's own spawn command.
                var id = S(step, "structure", "");
                var slot = Nn(step, "slot") is double sl ? (int)sl : Probes.LocalSlot;
                var phase = Enum.Parse<KingArt.BattleLib.Systems.StructurePhaseSpawnOption>(S(step, "phase", "LastPhase"), true);
                var game = GameState.Game;
                if (game == null) { r.Passed = false; r.Message = "no Game object"; break; }
                var before = Probes.Own(id, EntityType.Structure).Count;
                var at = step.TryGetProperty("at", out var a) ? a.EnumerateArray().Select(p => (p[0].GetSingle(), p[1].GetSingle())).ToList() : new();
                foreach (var (x, y) in at)
                {
                    game.SpawnStructure(id, (BattleSlotId)slot, phase, new Vectrics.Vector2D(x, y), (float)N(step, "direction", 0));
                    TestPlugin.L.LogInfo($"Spawned {id} for slot {slot} at ({x}, {y}), {phase}.");
                    yield return 0.3f;
                }
                var until = Now + 5;
                while (Probes.Own(id, EntityType.Structure).Count < before + at.Count && Now < until) yield return 0.2f;
                var after = Probes.Own(id, EntityType.Structure).Count;
                r.Passed = after >= before + at.Count;
                r.Expected = $"{at.Count} more {id}";
                r.Observed = $"{before} -> {after}";
                break;
            }

            case "setHealth":
            {
                // Test arena: damage an own structure so auto-repair has something to repair.
                var ids = Probes.Own(S(step, "unit", ""), Test.Spot, EntityType.Structure);
                var pct = (float)N(step, "percent", 50);
                var done = new List<int>();
                foreach (var id in ids)
                {
                    try { SetScriptGroupHealthPercentAction.SetHealthPercent(id, pct); done.Add(id); }
                    catch { /* gone */ }
                }
                r.Passed = done.Count > 0;
                r.Expected = $"health set to {pct}%";
                r.Observed = string.Join(", ", done.Select(id => "#" + id));
                yield return 0.5f;
                break;
            }

            case "attack":
            {
                // Test arena: give enemy units an explicit attack order instead of letting their AI pick targets.
                var attackers = Probes.Enemies(S(step, "unit", ""), Test.Spot);
                var targets = Probes.Own(S(step, "target", ""), Test.Spot, EntityType.Structure);
                var orders = Battle.OrderSystem;
                if (orders == null || attackers.Count == 0 || targets.Count == 0)
                {
                    r.Passed = false;
                    r.Expected = "attackers and targets for an attack order";
                    r.Observed = $"attackers {attackers.Count}, targets {targets.Count}, orders {orders != null}";
                    break;
                }
                var atk = new Il2CppSystem.Collections.Generic.List<int>();
                foreach (var id in attackers) atk.Add(id);
                var tgt = new Il2CppSystem.Collections.Generic.List<int>();
                foreach (var id in targets) tgt.Add(id);
                try
                {
                    orders.AddAttackTargetOrder(atk, tgt, false, false, null, OrderExecutionType.Override);
                    r.Passed = true;
                }
                catch (Exception e)
                {
                    r.Passed = false;
                    r.Message = e.GetType().Name + ": " + e.Message;
                }
                r.Observed = $"{attackers.Count} attacker(s) -> {targets.Count} target(s)";
                yield return 0.5f;
                break;
            }

            case "assert":
            case "waitUntil":
            {
                var timeout = kind == "waitUntil" ? N(step, "timeout", 10) : N(step, "timeout", 0);
                var until = Now + timeout;
                while (true)
                {
                    var (ok, expected, observed) = Check(step);
                    r.Expected = expected; r.Observed = observed;
                    if (ok) { r.Passed = true; break; }
                    if (Now >= until) { r.Passed = false; break; }
                    yield return 0.25f;
                }
                if (kind == "waitUntil" && r.Passed == false && B(step, "optional") == true) { r.Passed = null; r.Message = "condition not met (optional)"; }
                break;
            }

            case "editor":
            {
                // Test-only: open the mod's editor on a unit / button / tab (no mouse needed), or close it.
                if (B(step, "close") == true) BetterHotkeys.Editor.TestClose();
                else if (B(step, "reopen") == true) BetterHotkeys.Editor.TestReopen();
                else if (S(step, "setField", null) is string field) BetterHotkeys.Editor.TestEdit(field, S(step, "value", ""));
                else if (S(step, "capture", null) is string cap) BetterHotkeys.Editor.TestCapture(cap == "start");
                else if (S(step, "click", null) is string click)
                {
                    if (!BetterHotkeys.Editor.TestClick(click)) { r.Passed = false; r.Message = $"no slot '{click}' shown"; }
                }
                else BetterHotkeys.Editor.TestShow(S(step, "unit", null), S(step, "slot", null), S(step, "tab", null), S(step, "faction", null));
                yield return (float)N(step, "settle", 1.0);
                r.Observed = BetterHotkeys.Editor.TestState();
                // Optional checks on what the editor shows: every "contains" text in its state.
                // ... and no "lacks" text.
                var want = L(step, "contains");
                var lacks = L(step, "lacks");
                var missing = want.Where(w => !r.Observed.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                var present = lacks.Where(w => r.Observed.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                if (want.Count + lacks.Count > 0)
                {
                    r.Expected = "editor state" + (want.Count > 0 ? " contains " + string.Join(", ", want) : "") +
                                 (lacks.Count > 0 ? " without " + string.Join(", ", lacks) : "");
                    if (missing.Count + present.Count > 0)
                    {
                        r.Passed = false;
                        r.Message = string.Join("; ", new[] { missing.Count > 0 ? "missing: " + string.Join(", ", missing) : null,
                                                              present.Count > 0 ? "present: " + string.Join(", ", present) : null }.Where(x => x != null));
                    }
                    else r.Passed = true;
                }
                break;
            }

            case "stats":
            {
                // Test-only: the editor's computed stats for one item (kind: unit / ability / upgrade / research).
                var tip = BetterHotkeys.Tooltips.For(S(step, "kind", "unit"), S(step, "id", ""));
                r.Observed = tip == null ? "(no data)" : string.Join(" /// ", tip.Stats.SelectMany(x => x.Lines.Select(l => $"[{x.Title}] {l}")));
                TestPlugin.L.LogInfo($"Stats {S(step, "kind", "unit")} {S(step, "id", "")}:\n  " + r.Observed.Replace(" /// ", "\n  "));
                var want = L(step, "contains");
                var missing = want.Where(w => !r.Observed.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                r.Expected = "stats contain " + string.Join(", ", want);
                if (missing.Count > 0) { r.Passed = false; r.Message = "missing: " + string.Join(", ", missing); }
                else r.Passed = true;
                yield return 0f;
                break;
            }

            case "screenshot":
            {
                var file = System.IO.Path.Combine(TestPlugin.Dir, $"shot-{S(step, "name", index.ToString())}.png");
                UnityEngine.ScreenCapture.CaptureScreenshot(file);
                yield return 1.0f;
                r.Observed = file;
                break;
            }

            case "dump":
            {
                var unit = S(step, "unit", "");
                var lines = new List<string>();
                var dtype = Enum.TryParse<EntityType>(S(step, "type", "Unit"), true, out var dt) ? dt : EntityType.Unit;
                foreach (var e in Probes.Own(unit, B(step, "anywhere") == true ? null : Test.Spot, dtype).Take((int)N(step, "max", 3)))
                {
                    lines.Add($"#{e} {Probes.Id(e)} abilities: {string.Join(", ", Probes.Abilities(e, "").Select(a => a.id + (a.auto ? "(auto)" : "")))}");
                    lines.Add($"#{e} upgrades: {string.Join(" | ", Probes.UpgradeSlots(e).Select(SlotText))}");
                }
                r.Observed = string.Join("\n", lines);
                break;
            }

            default:
                r.Passed = false;
                r.Message = $"unknown step '{kind}'";
                break;
        }
    }

    /// <summary>The engine's current card and what each HUD badge actually shows, for key/badge tests.</summary>
    private static string CardText()
    {
        var lines = new List<string>();
        foreach (var e in BetterHotkeys.Engine.Card)
        {
            string kind = "?", shown = "?";
            try
            {
                kind = e.Button.Kind;
                var ci = e.Button.View?.ControlsInfo;
                shown = ci == null ? "?" : ci.IsVisible ? ci.PrimaryKey : "(hidden)";
            }
            catch { /* button gone */ }
            lines.Add($"{kind} {e.Slot} {e.OrderId} chord {e.Chord} blocked {e.Blocked} owned {e.GameOwned} passive {e.Passive} shown {shown}");
        }
        return string.Join("\n", lines);
    }

    private static string SlotText(Probes.UpgradeSlotView s) =>
        $"slot {s.Id} {s.State}{(s.Upgrade != null ? ": " + s.Upgrade : "")} [" +
        string.Join(", ", s.Options.Select(o => $"{o.id} {string.Join("+", o.cost.Select(c => $"{c.amount:0.#} {c.type}"))}{(o.available ? "" : " (" + o.reason + ")")}")) + "]";

    /// <summary>Keys to hold, modifiers first. Parts: Ctrl / Shift / Alt, {ability-or-order-id} (the key the mod's
    /// current card has for it), or a key in the profile format (layout character or Unity key name, via Chord.Parse).</summary>
    private static List<InputKey> ParseKeys(string chord, out string why)
    {
        why = null;
        var result = new List<InputKey>();
        foreach (var raw in chord.Split('+'))
        {
            var p = raw.Trim();
            if (p.Length == 0) continue;
            switch (p.ToLowerInvariant())
            {
                case "ctrl": case "control": result.Add(new InputKey(Key.LeftCtrl)); continue;
                case "shift": result.Add(new InputKey(Key.LeftShift)); continue;
                case "alt": result.Add(new InputKey(Key.LeftAlt)); continue;
            }
            if (p.StartsWith("{") && p.EndsWith("}"))
            {
                var want = p.Substring(1, p.Length - 2);
                if (want.StartsWith("slot:"))
                {
                    // {slot:Order_Slot_5}: the game's own key for that card slot (whatever the mod set).
                    var sc = BetterHotkeys.Bindings.SlotChordAnywhere(want.Substring(5));
                    if (!sc.Valid) { why = $"the game has no key for {want}"; return null; }
                    if (sc.Ctrl && !result.Contains(new InputKey(Key.LeftCtrl))) result.Insert(0, new InputKey(Key.LeftCtrl));
                    if (sc.Shift && !result.Contains(new InputKey(Key.LeftShift))) result.Insert(0, new InputKey(Key.LeftShift));
                    if (sc.Alt && !result.Contains(new InputKey(Key.LeftAlt))) result.Insert(0, new InputKey(Key.LeftAlt));
                    result.Add(sc.Key);
                    continue;
                }
                var entry = Engine.Card.FirstOrDefault(c => c.OrderId != null && c.OrderId.Contains(want, StringComparison.OrdinalIgnoreCase) && c.Chord.Valid);
                if (entry == null)
                {
                    why = $"no button '{want}' on the card of {Engine.CardUnit ?? "(nothing)"}: {string.Join(", ", Engine.Card.Select(c => c.OrderId))}";
                    return null;
                }
                if (entry.Chord.Ctrl && !result.Contains(new InputKey(Key.LeftCtrl))) result.Insert(0, new InputKey(Key.LeftCtrl));
                if (entry.Chord.Shift && !result.Contains(new InputKey(Key.LeftShift))) result.Insert(0, new InputKey(Key.LeftShift));
                if (entry.Chord.Alt && !result.Contains(new InputKey(Key.LeftAlt))) result.Insert(0, new InputKey(Key.LeftAlt));
                result.Add(entry.Chord.Key);
                continue;
            }
            var c = Chord.Parse(p);
            if (!c.Valid) { why = $"unknown key '{p}'"; return null; }
            result.Add(c.Key);
        }
        if (result.Count == 0) why = "empty";
        return result.Count == 0 ? null : result;
    }

    /// <summary>Rebinds the game's own action directly (not via GameActionKeys), as the Controls-menu would:
    /// its first keyboard/mouse binding takes the key, the others are cleared. Restored by RestoreNativeGameKeys.</summary>
    private static string SetNativeGameKey(string path, string text)
    {
        var chord = BetterHotkeys.Chord.Parse(text);
        if (!chord.Valid || chord.Ctrl || chord.Shift || chord.Alt)
            throw new InvalidOperationException($"nativeGameAction needs one plain key or mouse button, got '{text}'");
        var plain = BetterHotkeys.Chord.PathOf(chord.Key);
        InputAction action = null;
        var enabled = InputSystem.ListEnabledActions();
        for (var i = 0; i < enabled.Count; i++)
            if (string.Equals($"{enabled[i].actionMap?.name}/{enabled[i].name}", path, StringComparison.OrdinalIgnoreCase)) { action = enabled[i]; break; }
        if (action == null) throw new InvalidOperationException($"game action '{path}' is not enabled");
        var map = action.actionMap;
        var wasEnabled = map != null && map.enabled;
        if (wasEnabled) map.Disable();
        var replaced = 0;
        try
        {
            var bindings = action.bindings.ToArray();
            for (var i = 0; i < bindings.Length; i++)
            {
                var b = bindings[i];
                if (b.isComposite || b.isPartOfComposite) continue;
                var p = b.effectivePath ?? "";
                if (!(p.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase) || p.StartsWith("<Mouse>", StringComparison.OrdinalIgnoreCase))) continue;
                NativeUndo.Add((action, i, b.overridePath));
                action.ApplyBindingOverride(i, replaced == 0 ? plain : "");
                replaced++;
            }
            if (replaced == 0) throw new InvalidOperationException($"game action '{path}' has no keyboard or mouse binding to replace");
        }
        finally { if (wasEnabled) map.Enable(); }
        BetterHotkeys.Bindings.Refresh();
        BetterHotkeys.GameKeys.Forget();
        BetterHotkeys.Engine.ForceRebuild();
        return $"{path} -> {chord.ToLabel()} ({replaced} binding{(replaced == 1 ? "" : "s")} replaced)";
    }

    /// <summary>Put back the game's own override paths changed by SetNativeGameKey.</summary>
    private static void RestoreNativeGameKeys()
    {
        if (NativeUndo.Count == 0) return;
        foreach (var (action, index, original) in Enumerable.Reverse(NativeUndo))
        {
            if (action == null || action.WasCollected) continue;
            try
            {
                if (original == null) action.RemoveBindingOverride(index);
                else action.ApplyBindingOverride(index, original);
            }
            catch { /* action gone with its asset */ }
        }
        NativeUndo.Clear();
        BetterHotkeys.Bindings.Refresh();
        BetterHotkeys.GameKeys.Forget();
        BetterHotkeys.Engine.ForceRebuild();
    }

    // ---------- checks ----------

    private static string Fmt(float v) => float.IsNaN(v) ? "NaN" : v.ToString("0.##", CultureInfo.InvariantCulture);

    private (bool ok, string expected, string observed) Check(JsonElement step)
    {
        var what = S(step, "what", "?");
        switch (what)
        {
            case "resource":
            {
                var type = S(step, "type", "Requisition");
                var v = Probes.Resource(type, Nn(step, "slot") is double sl ? (int)sl : null);
                var eq = Nn(step, "equals"); var min = Nn(step, "min"); var max = Nn(step, "max");
                var tol = N(step, "tolerance", 0.5);
                var ok = !float.IsNaN(v) && (eq == null || Math.Abs(v - eq.Value) <= tol) && (min == null || v >= min) && (max == null || v <= max);
                return (ok, $"{type} {(eq != null ? "= " + eq : "")}{(min != null ? " >= " + min : "")}{(max != null ? " <= " + max : "")}", $"{type} {Fmt(v)}");
            }

            case "income":
            {
                var gather = B(step, "gather");
                var g = Probes.CanGather(Nn(step, "slot") is double sl ? (int)sl : null);
                var inc = Probes.NetIncome(S(step, "type", "Requisition"));
                var maxIncome = Nn(step, "maxNetIncome");
                var ok = (gather == null || g == gather) && (maxIncome == null || inc <= maxIncome);
                return (ok, $"can gather {gather?.ToString() ?? "any"}{(maxIncome != null ? $", net income <= {maxIncome}" : "")}", $"can gather {g}, net income {Fmt(inc)}/s");
            }

            case "units":
            {
                var unit = S(step, "unit", "");
                var n = Probes.Own(unit, Test.Spot).Count;
                var eq = Nn(step, "equals"); var min = Nn(step, "min");
                return ((eq == null || n == eq) && (min == null || n >= min), $"{unit}: {(eq != null ? "= " + eq : ">= " + min)}", $"{n} ({string.Join(", ", Probes.OwnUnitCounts().Select(kv => $"{kv.Value}x {kv.Key}"))})");
            }

            case "stance":
            {
                // Every selected unit's combat stance, read from the game's unit service (the simulation's state).
                var want = S(step, "equals", "");
                var units = KingArt.GameCore.ServiceLocator.GetService<Assets.Code.Entities.UnitService>();
                var seen = new List<string>();
                var ok = units != null;
                foreach (var e in Probes.Selected())
                {
                    var st = KingArt.BattleLib.Combat.CombatStance.Defensive;
                    var has = units != null && units.TryGetCurrentCombatStance(e, out st);
                    seen.Add(has ? $"#{e} {st}" : $"#{e} ?");
                    ok &= has && string.Equals(st.ToString(), want, StringComparison.OrdinalIgnoreCase);
                }
                ok &= seen.Count > 0;
                return (ok, $"every selected unit {want}", seen.Count == 0 ? "nothing selected" : string.Join(", ", seen));
            }

            case "selection":
            {
                var sel = Probes.Selected();
                var ids = sel.Select(Probes.Id).ToList();
                var count = Nn(step, "count");
                var include = L(step, "include"); var exclude = L(step, "exclude");
                var allOf = S(step, "allOwn"); // every own unit with this prefix must be selected
                var notNear = Floats(step, "notNear"); // no selected unit within this map circle [x, y, radius]
                var ok = count == null || sel.Count == count;
                foreach (var p in include) ok &= ids.Any(i => i != null && i.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                foreach (var p in exclude) ok &= !ids.Any(i => i != null && i.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                // "main": "same" / "changed": the main selected unit compared to the one before the last press.
                var mainWant = S(step, "main");
                var mainBefore = _lastPress?.Selection.FirstOrDefault() ?? -1;
                var mainNow = Probes.Selection?.MainSelection ?? -1;
                if (mainWant == "same") ok &= mainNow == mainBefore;
                else if (mainWant == "changed") ok &= mainNow != mainBefore;
                var missing = new List<int>();
                if (allOf != null)
                {
                    var excl = exclude;
                    missing = Probes.Own(allOf).Where(e => !sel.Contains(e) && !excl.Any(p => (Probes.Id(e) ?? "").StartsWith(p, StringComparison.OrdinalIgnoreCase))).ToList();
                    ok &= missing.Count == 0;
                }
                var nearIds = new List<int>();
                if (notNear != null && notNear.Count >= 3)
                {
                    foreach (var id in sel)
                    {
                        var pos = Probes.Position(id);
                        if (!pos.HasValue) continue;
                        var dx = pos.Value.x - notNear[0]; var dy = pos.Value.y - notNear[1];
                        if (dx * dx + dy * dy <= notNear[2] * notNear[2]) nearIds.Add(id);
                    }
                    ok &= nearIds.Count == 0;
                }
                var nearWanted = notNear != null && notNear.Count >= 3 ? $", none within {notNear[2]} of ({notNear[0]}, {notNear[1]})" : "";
                var nearSeen = nearIds.Count > 0 ? $"; too near: {string.Join(", ", nearIds.Select(Probes.Id))}" : "";
                return (ok, $"count {count?.ToString() ?? "any"}, include [{string.Join(",", include)}], exclude [{string.Join(",", exclude)}]{(allOf != null ? $", every own '{allOf}' unit" : "")}{nearWanted}",
                        $"{sel.Count} selected (main #{mainNow}, before the press #{mainBefore}): {string.Join(", ", ids.GroupBy(x => x).Select(g => $"{g.Count()}x {g.Key}"))}{(missing.Count > 0 ? $"; not selected: {string.Join(", ", missing.Select(Probes.Id))}" : "")}{nearSeen}");
            }

            case "repairers":
            {
                // Every selected squad has a repair ability (the idle-builder hotkey picks repair-capable builders).
                var sel = Probes.Selected();
                var bad = new List<int>();
                var seen = new List<string>();
                foreach (var e in sel)
                {
                    var repairs = Probes.Abilities(e, "repair");
                    if (repairs.Count == 0) bad.Add(e);
                    seen.Add("#" + e + " " + string.Join(",", repairs.Select(r => r.id)));
                }
                return (sel.Count > 0 && bad.Count == 0, "every selected unit can repair",
                    $"selected {sel.Count}, repairless [{string.Join(",", bad)}]: " + string.Join(" | ", seen));
            }

            case "autocast":
            {
                // On every selected squad (or every own squad of "unit") with an ability containing "ability".
                var ability = S(step, "ability", "");
                var unit = S(step, "unit");
                var on = B(step, "on");
                var toggled = B(step, "toggled") == true;
                var unchanged = B(step, "unchanged") == true;
                var ents = unit != null ? Probes.Own(unit, Test.Spot) : Probes.Selected();
                var obs = new List<string>();
                var ok = ents.Count > 0;
                var found = 0;
                foreach (var e in ents)
                    foreach (var (id, auto) in Probes.Abilities(e, ability))
                    {
                        found++;
                        var want = on;
                        if ((toggled || unchanged) && _lastPress != null && _lastPress.Abilities.TryGetValue(e, out var before))
                        {
                            var b = before.FirstOrDefault(x => x.id == id);
                            if (b.id != null) want = toggled ? !b.auto : b.auto;
                        }
                        if (want != null && auto != want) ok = false;
                        obs.Add($"#{e} {id}={(auto ? "on" : "off")}");
                    }
                ok &= found > 0;
                return (ok, $"'{ability}' auto-cast {(toggled ? "toggled since the last press" : unchanged ? "unchanged since the last press" : on?.ToString() ?? "?")}", obs.Count == 0 ? "no such ability on the squads" : string.Join(", ", obs));
            }

            case "upgrades":
            {
                // Per squad (selection at the last press, main selection first): how many slots hold the upgrade now.
                var upg = S(step, "upgrade", "");
                var state = S(step, "state", "any"); // any / installed / upgrading
                var basis = _lastPress?.Selection ?? Probes.SelectedMainFirst();
                var per = basis.Select(e =>
                {
                    var (i, u) = Probes.UpgradeCount(e, upg);
                    return state == "installed" ? i : state == "upgrading" ? u : i + u;
                }).ToList();
                var want = L(step, "perSquad").Select(int.Parse).ToList();
                var ok = want.Count == 0 || want.SequenceEqual(per);
                var total = Nn(step, "total");
                if (total != null) ok &= per.Sum() == total;
                return (ok, $"{upg} ({state}) per squad [{string.Join(",", want)}]{(total != null ? $", total {total}" : "")}",
                        $"[{string.Join(",", per)}] on {string.Join(", ", basis.Select(e => $"#{e}"))}; detail: " +
                        string.Join(" || ", basis.Select(e => $"#{e} " + string.Join(" | ", Probes.UpgradeSlots(e).Select(SlotText)))));
            }

            case "upgradePlan":
                return UpgradePlanOracle(step);

            case "file":
            {
                // A file of the mod's config folder (conflicts.txt...) contains a text.
                var path = System.IO.Path.Combine(BetterHotkeys.Profile.Dir, S(step, "name", ""));
                var contains = S(step, "contains", "");
                var text = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;
                var hit = text?.Split('\n').FirstOrDefault(l => l.Contains(contains, StringComparison.OrdinalIgnoreCase));
                return (hit != null, $"{S(step, "name", "")} has a line containing '{contains}'", text == null ? "no such file" : hit ?? "none");
            }

            case "uiText":
            {
                var text = BetterHotkeys.Editor.TestText();
                var want = L(step, "contains");
                var lacks = L(step, "lacks");
                var missing = want.Where(w => !text.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                var present = lacks.Where(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                var expected = "editor texts" + (want.Count > 0 ? " contain " + string.Join(", ", want) : "") +
                               (lacks.Count > 0 ? " without " + string.Join(", ", lacks) : "");
                var observed = text.Length > 3000 ? text.Substring(0, 3000) + " …" : text;
                if (missing.Count > 0) observed += " ; missing: " + string.Join(", ", missing);
                if (present.Count > 0) observed += " ; present: " + string.Join(", ", present);
                return (missing.Count == 0 && present.Count == 0, expected, observed);
            }

            case "log":
            {
                var contains = S(step, "contains", "");
                var since = S(step, "since", "press");
                var from = since == "start" ? 0 : since == "press" ? _lastPress?.LogIndex ?? 0 : _snapshots.TryGetValue(since, out var sn) ? sn.LogIndex : 0;
                var lines = TestPlugin.LogLines.Skip(from).Where(l => !l.StartsWith(TestPlugin.OwnLogPrefix) && l.Contains(contains, StringComparison.OrdinalIgnoreCase)).ToList();
                var absent = B(step, "absent") == true;
                var atLeast = (int)N(step, "count", 1);
                var ok = absent ? lines.Count == 0 : lines.Count >= atLeast;
                return (ok, $"log {(absent ? "has no" : atLeast > 1 ? $"has {atLeast}+" : "has a")} line(s) containing '{contains}' since {since}",
                        lines.Count == 0 ? "none" : string.Join(" /// ", lines.Take(5)));
            }

            case "card":
            {
                var text = CardText();
                var want = L(step, "contains");
                var lacks = L(step, "lacks");
                var missing = want.Where(w => !text.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                var present = lacks.Where(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                var expected = "card" + (want.Count > 0 ? " contains " + string.Join(", ", want) : "") +
                               (lacks.Count > 0 ? " without " + string.Join(", ", lacks) : "");
                return (missing.Count == 0 && present.Count == 0, expected, text);
            }

            case "attackMoveMode":
            {
                var active = KingArt.Input.InputModes.UnitAttackMoveInputMode.IsAttackMoveActive();
                var want = B(step, "active") ?? true;
                return (active == want, $"Attack Move input mode {(want ? "active" : "inactive")}", $"IsAttackMoveActive() {active}");
            }

            case "order":
            {
                var prefix = S(step, "unit", "");
                var ids = Probes.Own(prefix, Test.Spot, EntityType.Unit);
                var eq = S(step, "equals");
                var neq = S(step, "notEquals");
                var seen = new List<string>();
                var ok = ids.Count > 0;
                foreach (var id in ids)
                {
                    var ord = Probes.Order(id);
                    seen.Add("#" + id + " " + (ord ?? "?"));
                    if (eq != null) ok &= string.Equals(ord, eq, StringComparison.OrdinalIgnoreCase);
                    if (neq != null) ok &= !string.Equals(ord, neq, StringComparison.OrdinalIgnoreCase);
                }
                return (ok, $"order {(eq != null ? "= " + eq : neq != null ? "!= " + neq : "any")}", string.Join(", ", seen));
            }

            case "positions":
            {
                var prefix = S(step, "unit", S(step, "prefix", ""));
                var min = Nn(step, "min") ?? 1;
                var all = Probes.Positions(prefix);
                var text = string.Join("; ", all.Select(p =>
                    $"#{p.id} {p.ident} {(p.own ? "own" : "enemy")} ({p.x:0.#}, {p.y:0.#})"));
                return (all.Count >= min, $"positions of '{prefix}' ({all.Count} found, >= {min})", text);
            }

            case "health":
            {
                var unit = S(step, "unit", "");
                var type = Enum.TryParse<EntityType>(S(step, "type", "Structure"), true, out var et) ? et : EntityType.Structure;
                var ids = Probes.Own(unit, Test.Spot, type);
                var ratios = ids.Select(Probes.HealthRatio).ToList();
                var min = Nn(step, "min"); var max = Nn(step, "max");
                var ok = ids.Count > 0 && ratios.All(r => r >= 0 && (min == null || r >= min) && (max == null || r <= max));
                return (ok, $"{unit} health ratio{(min != null ? " >= " + min : "")}{(max != null ? " <= " + max : "")}",
                    string.Join(", ", ids.Select((id, i) => $"#{id} {ratios[i]:0.###}")));
            }

            case "group":
            {
                var g = (int)N(step, "group", 1);
                var members = Probes.GroupMembers(g);
                var count = Nn(step, "count");
                var snapName = S(step, "sameAs"); // a snapshot whose selection must equal the group
                var ok = count == null || members.Count == count;
                if (snapName != null && _snapshots.TryGetValue(snapName, out var sn))
                    ok &= sn.Selection.OrderBy(x => x).SequenceEqual(members);
                return (ok, $"group {g}: count {count?.ToString() ?? "any"}{(snapName != null ? $", = selection of '{snapName}'" : "")}",
                        $"{members.Count}: {string.Join(", ", members.Select(m => $"#{m} {Probes.Id(m)}"))}");
            }

            case "noosphere":
            {
                // Adeptus Mechanicus Noosphere network level of a slot (gates upgrades such as the Plasma Caliver).
                var slot = Nn(step, "slot") is double sl ? (int)sl : Probes.LocalSlot;
                var (current, achieved, points) = Probes.Noosphere(slot);
                var min = Nn(step, "min"); var max = Nn(step, "max");
                var ok = achieved >= 0 && (min == null || achieved >= min) && (max == null || achieved <= max);
                return (ok, $"slot {slot} noosphere level achieved{(min != null ? " >= " + min : "")}{(max != null ? " <= " + max : "")}",
                        $"current {current}, highest achieved {achieved}, points {points}");
            }

            case "gameAction":
            {
                // The keys a game input action has now (enabled actions), mod rebinds included: "keys" lists the
                // chords it must have, "absent" the ones it must not.
                var path = S(step, "action", "");
                var actions = UnityEngine.InputSystem.InputSystem.ListEnabledActions();
                UnityEngine.InputSystem.InputAction act = null;
                for (var i = 0; i < actions.Count; i++)
                    if (string.Equals($"{actions[i].actionMap?.name}/{actions[i].name}", path, StringComparison.OrdinalIgnoreCase)) { act = actions[i]; break; }
                if (act == null) return (false, $"{path} enabled", "no enabled action of that name");
                var have = BetterHotkeys.Bindings.ReadChords(act).Select(c => c.ToProfileString()).ToList();
                var want = L(step, "keys"); var not = L(step, "absent");
                var ok = want.All(w => have.Contains(BetterHotkeys.Chord.Parse(w).ToProfileString())) &&
                         !not.Any(w => have.Contains(BetterHotkeys.Chord.Parse(w).ToProfileString()));
                return (ok, $"{path} keys include [{string.Join(", ", want)}]{(not.Count > 0 ? $", not [{string.Join(", ", not)}]" : "")}",
                        $"[{string.Join(", ", have)}]");
            }

            case "research":
            {
                // A research option of your own buildings: "started" = researched, researching or queued.
                var id = S(step, "research", "");
                var want = S(step, "state", "started");
                var mine = BetterHotkeys.ResearchPlans.Offers().Where(o => string.Equals(o.option.Identifier, id, StringComparison.OrdinalIgnoreCase)).ToList();
                var started = mine.Any(o => o.option.IsResearched || o.option.QueuePosition >= 0 || o.option.IsOtherResearching);
                // "locked" = offered but not available now (a prerequisite isn't met).
                var ok = mine.Count > 0 && (want == "started" ? started : want == "locked" ? mine.All(o => !o.option.IsAvailable) : !started);
                return (ok, $"{id} {want}",
                        mine.Count == 0 ? "not offered by any of your buildings" :
                        string.Join("; ", mine.Select(o => $"#{o.building} researched {o.option.IsResearched}, queue {o.option.QueuePosition}, elsewhere {o.option.IsOtherResearching}, available {o.option.IsAvailable}{(o.option.IsAvailable ? "" : $" ({BetterHotkeys.ResearchPlans.WhyUnavailable(o.option)})")}")));
            }

            case "selectionIs":
            {
                // The current selection equals the selection of a snapshot (e.g. after pressing a group key).
                var name = S(step, "snapshot", "default");
                if (!_snapshots.TryGetValue(name, out var sn)) return (false, $"selection of snapshot '{name}'", "no such snapshot");
                var now = Probes.Selected().OrderBy(x => x).ToList();
                var want = sn.Selection.OrderBy(x => x).ToList();
                return (now.SequenceEqual(want), $"[{string.Join(",", want)}]", $"[{string.Join(",", now)}]");
            }

            default:
                return (false, $"known check", $"unknown check '{what}'");
        }
    }

    /// <summary>
    /// The upgrade-plan rule, computed from the game state captured just before the last key press: squads in
    /// selection order (main selection first), each squad's plan entries bought while the budget covers them,
    /// stop at the first one that doesn't fit. Compared with what each squad has in Upgrading/Installed slots now.
    /// </summary>
    private (bool, string, string) UpgradePlanOracle(JsonElement step)
    {
        var upg = S(step, "upgrade", "");
        var plan = (int)N(step, "plan", 1);
        var unit = S(step, "unit", "");
        var before = _lastPress;
        if (before == null) return (false, "a key press first", "no press yet");
        var budget = new Dictionary<string, float>(before.Resources);
        var expected = new List<int>();
        var stop = false;
        string costText = "?";
        foreach (var e in before.Selection)
        {
            var n = 0;
            if (!stop && (before.Units[e] ?? "").StartsWith(unit, StringComparison.OrdinalIgnoreCase))
            {
                var slots = before.Upgrades[e];
                var have = slots.Count(s => string.Equals(s.Upgrade, upg, StringComparison.OrdinalIgnoreCase));
                var free = slots.Where(s => s.State == "Free" && s.Options.Any(o => o.id == upg && o.available)).ToList();
                var remaining = Math.Min(plan - have, free.Count);
                for (var k = 0; k < remaining; k++)
                {
                    var cost = free[k].Options.First(o => o.id == upg).cost;
                    costText = string.Join(" + ", cost.Select(c => $"{c.amount:0.#} {c.type}"));
                    if (cost.Any(c => (budget.TryGetValue(c.type, out var b) ? b : 0) + 0.01f < c.amount)) { stop = true; break; }
                    foreach (var c in cost) budget[c.type] = (budget.TryGetValue(c.type, out var b) ? b : 0) - c.amount;
                    n++;
                }
            }
            expected.Add(n);
        }
        var observed = before.Selection.Select(e =>
        {
            var (i, u) = Probes.UpgradeCount(e, upg);
            var had = before.Upgrades[e].Count(s => string.Equals(s.Upgrade, upg, StringComparison.OrdinalIgnoreCase));
            return i + u - had;
        }).ToList();
        var spentReq = before.Resources["Requisition"] - Probes.Resource("Requisition");
        var spentPow = before.Resources["Power"] - Probes.Resource("Power");
        var expReq = before.Resources["Requisition"] - (budget.TryGetValue("Requisition", out var br) ? br : before.Resources["Requisition"]);
        var expPow = before.Resources["Power"] - (budget.TryGetValue("Power", out var bp) ? bp : before.Resources["Power"]);
        var ok = expected.SequenceEqual(observed) && Math.Abs(spentReq - expReq) < 0.6 && Math.Abs(spentPow - expPow) < 0.6;
        return (ok,
            $"new {upg} per squad [{string.Join(",", expected)}] (cost {costText}; budget req {Fmt(before.Resources["Requisition"])}, power {Fmt(before.Resources["Power"])}), spent req {Fmt(expReq)}, power {Fmt(expPow)}",
            $"[{string.Join(",", observed)}], spent req {Fmt(spentReq)}, power {Fmt(spentPow)}");
    }
}
