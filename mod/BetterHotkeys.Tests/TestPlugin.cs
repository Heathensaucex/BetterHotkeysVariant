// In-game test harness for Better Hotkeys. Inert unless BepInEx/config/BetterHotkeys.Tests/run.json exists when
// the game starts. Then: it builds the arena in memory, starts the mission, runs the request's tests one after
// another in that mission, writes results-<id>.json / summary-<id>.txt next to run.json, and either quits or
// waits in game for the next request (a run.json with a new id). status.json is a heartbeat (every 2 s) so
// tools/run_tests.sh can tell its own harness game from the player's game. Never shipped (see README.md).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace BetterHotkeys.Tests;

[BepInPlugin(Guid, "Better Hotkeys Tests", "0.2.0")]
[BepInDependency(BetterHotkeys.Plugin.Guid)]
public class TestPlugin : BasePlugin
{
    public const string Guid = "dow4.betterhotkeys.tests";
    internal static ManualLogSource L;
    internal static readonly List<string> LogLines = new();
    internal const string OwnLogPrefix = "[Info:Better Hotkeys Tests]";
    private static string _testDllHash, _modDllHash;
    private static Harmony _harmony;
    private static Capture _capture;
    private static Runner _runner;

    /// <summary>Set by the test host (BetterHotkeys.TestHost), which loads this plugin and the mod from bytes so a
    /// rebuild replaces them in the running game: the hashes of the loaded builds (no file to hash then).</summary>
    public static bool Hosted;
    public static string HostedTestHash, HostedModHash, HostedHostHash;

    public static string Dir => Path.Combine(Paths.ConfigPath, "BetterHotkeys.Tests");
    public static string RequestPath => Path.Combine(Dir, "run.json");

    public override void Load()
    {
        L = Log;
        if (!File.Exists(RequestPath))
        {
            L.LogInfo($"No run request ({RequestPath}): test harness inert.");
            return;
        }
        _testDllHash = Hosted ? HostedTestHash : Hash(typeof(TestPlugin).Assembly.Location);
        _modDllHash = Hosted ? HostedModHash : Hash(typeof(BetterHotkeys.Plugin).Assembly.Location);
        BepInEx.Logging.Logger.Listeners.Add(_capture = new Capture());
        // The mod's verbose log lines are part of what the tests check; keep them on without saving the player's cfg.
        try
        {
            BetterHotkeys.Plugin.DebugLog.ConfigFile.SaveOnConfigSet = false;
            BetterHotkeys.Plugin.DebugLog.Value = true;
        }
        catch (Exception e) { L.LogWarning($"Couldn't force Debug.Verbose: {e.Message}"); }
        _harmony = new Harmony(Guid);
        _harmony.PatchAll(typeof(TestPlugin).Assembly);
        KeyInjector.AllowBackgroundInput();
        if (Hosted) _runner = new Runner();
        else AddComponent<RunnerBehaviour>();
        L.LogInfo($"Test harness active (test dll {_testDllHash}, mod dll {_modDllHash}{(Hosted ? ", loaded by the test host" : "")}).");
    }

    /// <summary>Test host: one frame.</summary>
    public static void HostTick() => _runner?.Update();

    /// <summary>Test host: a new build may replace this one now (no request running).</summary>
    public static bool HostCanReload() => _runner == null || _runner.IsIdle;

    /// <summary>Test host: release keys, stop capturing the log, drop the Harmony patches.</summary>
    public static void HostUnload()
    {
        try { KeyInjector.ReleaseAll(); } catch { /* best effort */ }
        if (_capture != null) BepInEx.Logging.Logger.Listeners.Remove(_capture);
        _harmony?.UnpatchSelf();
        _runner = null;
        L?.LogInfo("Test harness unloaded (test host).");
    }

    private static string Hash(string path)
    {
        try { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(); }
        catch { return "?"; }
    }

    /// <summary>Heartbeat for the launcher: phase, current request, unix time, the hashes of the loaded dlls.</summary>
    internal static void WriteStatus(string phase, string requestId)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var json = JsonSerializer.Serialize(new
            {
                phase, request = requestId, time = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                testDll = _testDllHash, modDll = _modDllHash, hosted = Hosted, hostDll = HostedHostHash,
            });
            File.WriteAllText(Path.Combine(Dir, "status.json.tmp"), json);
            File.Move(Path.Combine(Dir, "status.json.tmp"), Path.Combine(Dir, "status.json"), true);
        }
        catch { /* best effort */ }
    }

    private static readonly JsonSerializerOptions ProfileJson = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static JsonNode _profileNode;

    /// <summary>The test's profile, in memory only (null = the mod's defaults; the player's profile.json is never
    /// used or written).</summary>
    internal static void UseProfile(JsonElement? p)
    {
        _profileNode = p.HasValue ? JsonNode.Parse(p.Value.GetRawText()) : JsonNode.Parse(JsonSerializer.Serialize(new Profile()));
        Apply();
    }

    /// <summary>Merge keys into the in-memory test profile (top level).</summary>
    internal static void MergeProfile(JsonElement set)
    {
        _profileNode ??= JsonNode.Parse(JsonSerializer.Serialize(Engine.Profile));
        var obj = _profileNode.AsObject();
        foreach (var kv in JsonNode.Parse(set.GetRawText()).AsObject().ToList())
            obj[kv.Key] = kv.Value == null ? null : JsonNode.Parse(kv.Value.ToJsonString());
        Apply();
    }

    /// <summary>While tests run, the mod's profile folder is BetterHotkeys.Tests/profile (the player's cards.json
    /// copied in, read only); idle, it's the player's folder, with their profile.</summary>
    internal static void TestFolder(bool on)
    {
        var dir = on ? System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "BetterHotkeys.Tests", "profile") : null;
        if (BetterHotkeys.Profile.DirOverride == dir) return;
        if (on)
        {
            System.IO.Directory.CreateDirectory(dir);
            var cards = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "BetterHotkeys", "cards.json");
            var copy = System.IO.Path.Combine(dir, "cards.json");
            try { if (System.IO.File.Exists(cards) && !System.IO.File.Exists(copy)) System.IO.File.Copy(cards, copy); } catch { /* best-effort */ }
        }
        else _profileNode = null;
        Engine.UseDir(dir);
    }

    internal static void WriteProfileFile(JsonElement set)
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(Engine.Profile)).AsObject();
        foreach (var kv in JsonNode.Parse(set.GetRawText()).AsObject().ToList())
            node[kv.Key] = kv.Value == null ? null : JsonNode.Parse(kv.Value.ToJsonString());
        JsonSerializer.Deserialize<Profile>(node.ToJsonString(), ProfileJson).Save();
        L.LogInfo("Test wrote profile.json: " + set.GetRawText());
    }

    private static void Apply()
    {
        Engine.Profile = JsonSerializer.Deserialize<Profile>(_profileNode.ToJsonString(), ProfileJson);
        Engine.ForceRebuild();
        L.LogInfo("Test profile in use (memory only): " + _profileNode.ToJsonString());
    }

    private sealed class Capture : ILogListener
    {
        public LogLevel LogLevelFilter => LogLevel.All;
        public void LogEvent(object sender, LogEventArgs e)
        {
            lock (LogLines) LogLines.Add($"[{e.Level}:{e.Source?.SourceName}] {e.Data}");
        }
        public void Dispose() { }
    }
}

public class TestResult
{
    public string Name { get; set; }
    public string Description { get; set; }
    public bool Passed { get; set; }
    /// <summary>The arena couldn't provide what the test needs: a harness/setup problem, not a mod result.</summary>
    public string SetupFailure { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<StepResult> Steps { get; set; } = new();
    public int StepCount { get; set; }
}

public static class Results
{
    public static readonly List<TestResult> Tests = new();
    public static readonly List<string> Errors = new();
    public static readonly Dictionary<string, string> Info = new();
    public static StepResult Current;
    public static TestResult CurrentTest;
    public static string Phase = "Idle";
    private static DateTime _started = DateTime.Now;

    public static void Clear() { Tests.Clear(); Errors.Clear(); Info.Clear(); CurrentTest = null; _started = DateTime.Now; }

    public static void Error(string msg)
    {
        Errors.Add(msg);
        TestPlugin.L.LogError("TEST ERROR: " + msg);
    }

    public static void BeginTest(RunSpec spec)
    {
        CurrentTest = new TestResult { Name = spec.Name, Description = spec.Description, StepCount = spec.Steps.Count };
        Tests.Add(CurrentTest);
    }

    public static void TestError(string msg)
    {
        CurrentTest?.Errors.Add(msg);
        TestPlugin.L.LogError($"TEST ERROR ({CurrentTest?.Name}): {msg}");
    }

    public static void SetupFailed(string msg)
    {
        if (CurrentTest == null) return;
        CurrentTest.SetupFailure = msg;
        TestPlugin.L.LogError($"SETUP FAILED ({CurrentTest.Name}): {msg}");
    }

    public static void EndTest()
    {
        var t = CurrentTest;
        if (t == null) return;
        t.Passed = t.SetupFailure == null && t.Errors.Count == 0 && t.Steps.Count == t.StepCount && t.Steps.All(s => s.Passed != false);
        TestPlugin.L.LogInfo($"=== Test {t.Name}: {(t.Passed ? "PASSED" : "FAILED")} ===");
        CurrentTest = null;
    }

    public static void Log(StepResult r)
    {
        CurrentTest?.Steps.Add(r);
        var tag = r.Passed == null ? "    " : r.Passed.Value ? "PASS" : "FAIL";
        TestPlugin.L.LogInfo($"[{tag}] step {r.Index} {r.Do} {r.Label}: expected {r.Expected} | observed {r.Observed}{(r.Message != null ? " | " + r.Message : "")}");
    }

    public static bool Passed(RunRequest req) => Errors.Count == 0 && Tests.Count == (req?.Tests.Count ?? -1) && Tests.All(t => t.Passed);

    public static void Write(RunRequest req)
    {
        try
        {
            Directory.CreateDirectory(TestPlugin.Dir);
            var id = req?.Id ?? "none";
            var passed = Passed(req);
            var doc = new
            {
                request = id, passed, phase = Phase, started = _started.ToString("s"), finished = DateTime.Now.ToString("s"),
                errors = Errors, arena = Arena.Notes, info = Info, tests = Tests,
            };
            File.WriteAllText(Path.Combine(TestPlugin.Dir, $"results-{id}.json"), JsonSerializer.Serialize(doc, RunSpec.Json));
            var sb = new StringBuilder();
            sb.AppendLine($"{(passed ? "PASSED" : "FAILED")}: request {id}: {Tests.Count(t => t.Passed)}/{req?.Tests.Count} test(s) passed");
            foreach (var e in Errors) sb.AppendLine("  ERROR " + e);
            foreach (var n in Arena.Notes) sb.AppendLine("  arena: " + n);
            foreach (var kv in Info) sb.AppendLine($"  {kv.Key}: {kv.Value}");
            foreach (var t in Tests)
            {
                sb.AppendLine($"== {(t.Passed ? "PASSED" : t.SetupFailure != null ? "SETUP FAILED" : "FAILED")} {t.Name} ({t.Steps.Count(s => s.Passed == true)} checks passed, " +
                              $"{t.Steps.Count(s => s.Passed == false)} failed, {t.Steps.Count}/{t.StepCount} steps run)");
                if (t.SetupFailure != null) sb.AppendLine("  SETUP FAILED (the arena, not the mod): " + t.SetupFailure);
                foreach (var e in t.Errors) sb.AppendLine("  ERROR " + e);
                foreach (var s in t.Steps)
                {
                    var tag = s.Passed == null ? "    " : s.Passed.Value ? "PASS" : "FAIL";
                    sb.AppendLine($"  [{tag}] {s.Index,2} {s.Do} {s.Label}".TrimEnd());
                    if (s.Expected != null) sb.AppendLine($"         expected: {s.Expected}");
                    if (s.Observed != null) sb.AppendLine($"         observed: {s.Observed}");
                    if (s.Message != null) sb.AppendLine($"         {s.Message}");
                }
            }
            // The summary last: the launcher waits for it.
            File.WriteAllText(Path.Combine(TestPlugin.Dir, $"summary-{id}.txt"), sb.ToString());
            TestPlugin.L.LogInfo("Results written:\n" + sb);
        }
        catch (Exception e) { TestPlugin.L.LogError($"Couldn't write results: {e}"); }
    }
}
