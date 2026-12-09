using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Pooling;
using NUnit.Framework;
using UnityEngine;

namespace GameCore.DebugTools.Tests
{
    public sealed class GameCoreDebugTests
    {
        private enum TestMode { Easy, Normal, Hard }

        private static int s_CheatIntResult;
        private static float s_CheatFloatResult;
        private static bool s_CheatBoolResult;
        private static string s_CheatStringResult;

        [DebugOption("UnitTestOpt", "God Mode")]
        private static bool s_OptGodMode;

        [DebugOption("UnitTestOpt", "Speed", min: 1f, max: 20f)]
        private static float s_OptSpeed { get; set; } = 5f;

        [DebugOption("UnitTestOpt", "Mode")]
        private static TestMode s_OptMode = TestMode.Normal;

        [DebugCommand("UnitTest", "Set Test Values")]
        private static void TestParameterizedCommand(int count, float scale, bool flag, string tag)
        {
            s_CheatIntResult = count;
            s_CheatFloatResult = scale;
            s_CheatBoolResult = flag;
            s_CheatStringResult = tag;
        }

        [Test]
        public void DebugLogBuffer_RingCapacity_Collapse_SearchAndExportErrors_WorkCleanly()
        {
            var buf = new DebugLogBuffer(capacity: 20);
            for (int i = 0; i < 25; i++)
                buf.Add($"Log #{i}", "stack", LogType.Log);

            // Capacity capped at 20 -> oldest 5 evicted
            Assert.AreEqual(20, buf.TotalCount);
            Assert.AreEqual(20, buf.LogCount);

            // Add duplicate warnings + 1 error
            buf.Add("[Audio] Clip missing", "AudioService.cs:42", LogType.Warning);
            buf.Add("[Audio] Clip missing", "AudioService.cs:42", LogType.Warning);
            buf.Add("[UI] NullRef in Popup", "UIService.cs:99", LogType.Error);

            Assert.AreEqual(20, buf.TotalCount);
            Assert.AreEqual(2, buf.WarningCount);
            Assert.AreEqual(1, buf.ErrorCount);

            // Filter by keyword + Collapse duplicates
            var filtered = new List<DebugLogEntry>();
            buf.CopyFilteredTo(filtered, showLog: false, showWarning: true, showError: true, searchQuery: "Audio", collapse: true);
            Assert.AreEqual(1, filtered.Count);
            Assert.AreEqual(2, filtered[0].CollapseCount);

            // Export errors only
            string errors = buf.ExportErrorsText();
            Assert.IsTrue(errors.Contains("NullRef in Popup"));
            Assert.IsFalse(errors.Contains("Clip missing"));

            buf.Clear();
            Assert.AreEqual(0, buf.TotalCount);
            Assert.AreEqual(0, buf.ErrorCount);
        }

        [Test]
        public void DebugCommandRegistry_AttributeDiscovery_ParameterizedInvoke_AndRuntimeWatches_Work()
        {
            DebugCommandRegistry.ClearAllForTest();

            // 1. Runtime Action, Toggle, Watch
            int clicks = 0;
            bool godMode = false;
            CoreDebug.Register("Combat", "Kill All", () => clicks++);
            CoreDebug.RegisterToggle("Combat", "God Mode", () => godMode, v => godMode = v);
            CoreDebug.Watch("Gold", () => "12345");

            var cmds = DebugCommandRegistry.Commands;
            var killCmd = cmds.FirstOrDefault(c => c.Category == "Combat" && c.Label == "Kill All");
            Assert.IsNotNull(killCmd);
            killCmd.SimpleAction.Invoke();
            Assert.AreEqual(1, clicks);

            var toggleCmd = cmds.FirstOrDefault(c => c.Category == "Combat" && c.Label == "God Mode");
            Assert.IsNotNull(toggleCmd);
            toggleCmd.ToggleSetter(true);
            Assert.IsTrue(toggleCmd.ToggleGetter());

            Assert.AreEqual(1, DebugCommandRegistry.Watches.Count);
            Assert.AreEqual("12345", DebugCommandRegistry.Watches[0].Provider());

            // 2. Reflected [DebugCommand] with int/float/bool/string args
            var paramCmd = cmds.FirstOrDefault(c => c.Category == "UnitTest" && c.Label == "Set Test Values");
            Assert.IsNotNull(paramCmd);
            Assert.AreEqual(DebugCommandKind.Parameterized, paramCmd.Kind);

            bool ok = DebugCommandRegistry.TryInvokeParameterized(paramCmd, new[] { "42", "2.5", "true", "boss" }, out string err);
            Assert.IsTrue(ok, err);
            Assert.AreEqual(42, s_CheatIntResult);
            Assert.AreEqual(2.5f, s_CheatFloatResult, 0.001f);
            Assert.IsTrue(s_CheatBoolResult);
            Assert.AreEqual("boss", s_CheatStringResult);

            // Invalid int input rejected cleanly
            bool bad = DebugCommandRegistry.TryInvokeParameterized(paramCmd, new[] { "not_an_int", "1", "false", "x" }, out string badErr);
            Assert.IsFalse(bad);
            Assert.IsNotEmpty(badErr);

            // Cleanup
            CoreDebug.Unregister("Combat", "Kill All");
            CoreDebug.UnregisterWatch("Gold");
            Assert.AreEqual(0, DebugCommandRegistry.Watches.Count);

            // 3. CLI command registration, usage autocomplete list, history navigation & 'help'
            int cliGold = 0;
            CoreDebug.RegisterCliCommand("gold", "gold 1000", args =>
            {
                if (int.TryParse(args, out int amt)) cliGold += amt;
            });
            var usages = DebugCommandRegistry.GetAllCliUsages();
            Assert.IsTrue(usages.Contains("gold 1000"));
            Assert.IsTrue(DebugCommandRegistry.ExecuteCliCommand("gold 750", out _));
            Assert.AreEqual(750, cliGold);
            Assert.IsTrue(DebugCommandRegistry.ExecuteCliCommand("help", out string helpText));
            Assert.IsTrue(helpText.Contains("gold 1000"));
            Assert.AreEqual("help", DebugCommandRegistry.NavigateHistoryUp());
            Assert.AreEqual("gold 750", DebugCommandRegistry.NavigateHistoryUp());
            Assert.AreEqual("help", DebugCommandRegistry.NavigateHistoryDown());
            CoreDebug.UnregisterCliCommand("gold");

            // 4. [DebugOption] discovery & 2-way binding (bool, float range, Enum)
            var opts = DebugCommandRegistry.Options;
            var godOpt = opts.FirstOrDefault(o => o.Category == "UnitTestOpt" && o.Label == "God Mode");
            var spdOpt = opts.FirstOrDefault(o => o.Category == "UnitTestOpt" && o.Label == "Speed");
            var modeOpt = opts.FirstOrDefault(o => o.Category == "UnitTestOpt" && o.Label == "Mode");
            Assert.IsNotNull(godOpt);
            Assert.IsNotNull(spdOpt);
            Assert.IsNotNull(modeOpt);
            Assert.IsTrue(spdOpt.HasRange);
            godOpt.Setter(true);
            spdOpt.Setter(14.5f);
            modeOpt.Setter(TestMode.Hard);
            Assert.IsTrue(s_OptGodMode);
            Assert.AreEqual(14.5f, s_OptSpeed, 0.001f);
            Assert.AreEqual(TestMode.Hard, s_OptMode);

            // 5. Fuzzy search & Pin to Screen
            Assert.IsTrue(DebugCommandRegistry.FuzzyMatch("Add 1000 Gold", "gld"));
            Assert.IsFalse(DebugCommandRegistry.FuzzyMatch("Add 1000 Gold", "xyz"));
            Assert.IsTrue(DebugCommandRegistry.TogglePin("Combat::Kill All"));
            Assert.AreEqual(1, DebugCommandRegistry.PinnedCount);
            DebugCommandRegistry.ClearAllPins();
            Assert.AreEqual(0, DebugCommandRegistry.PinnedCount);
        }

        private sealed class FakePlayerInstance
        {
            [DebugOption("PlayerInst", "Health", min: 0f, max: 100f)]
            public int Hp = 50;

            [DebugCommand("PlayerInst", "Heal Full")]
            public void HealFull() => Hp = 100;
        }

        [Test]
        public void DebugSuitePro_InstanceBinding_Macros_RegexChannels_SkinAndMemoryDiff_WorkCleanly()
        {
            DebugCommandRegistry.ClearAllForTest();

            // 1. Live Instance Binding + Unregister
            var player = new FakePlayerInstance();
            using (CoreDebug.RegisterObject(player, "HeroLive"))
            {
                var hpOpt = DebugCommandRegistry.Options.FirstOrDefault(o => o.Category == "HeroLive" && o.Label == "Health");
                var healCmd = DebugCommandRegistry.Commands.FirstOrDefault(c => c.Category == "HeroLive" && c.Label == "Heal Full");
                Assert.IsNotNull(hpOpt);
                Assert.IsNotNull(healCmd);
                hpOpt.Setter(25);
                Assert.AreEqual(25, player.Hp);
                healCmd.SimpleAction.Invoke();
                Assert.AreEqual(100, player.Hp);
            }
            Assert.IsNull(DebugCommandRegistry.Commands.FirstOrDefault(c => c.Category == "HeroLive"));

            // 2. Semicolon CLI chaining + Persistent Macro
            int counter = 0;
            CoreDebug.RegisterCliCommand("inc", "inc <n>", a => { if (int.TryParse(a, out int n)) counter += n; });
            Assert.IsTrue(DebugCommandRegistry.ExecuteCliCommand("inc 5; inc 10", out _));
            Assert.AreEqual(15, counter);
            Assert.IsTrue(DebugCommandRegistry.ExecuteCliCommand("macro boost = inc 20; inc 30", out _));
            Assert.IsTrue(DebugCommandRegistry.ExecuteCliCommand("boost", out _));
            Assert.AreEqual(65, counter);

            // 3. LogBuffer channel extraction, Regex, Exclude (!term) & Channel Isolate/Mute
            var buf = new DebugLogBuffer(64);
            buf.Add("<b><color=#61AFEF>[Audio]</color></b> Clip_Jump played", "s", LogType.Log);
            buf.Add("[UI] Opened ShopPopup #42", "s", LogType.Log);
            buf.Add("[Combat] Crit damage 999", "s", LogType.Warning);
            Assert.Contains("Audio", buf.GetDiscoveredChannels());
            Assert.Contains("UI", buf.GetDiscoveredChannels());

            var filtered = new List<DebugLogEntry>();
            buf.CopyFilteredTo(filtered, true, true, true, searchQuery: @"ShopPopup #\d+", collapse: false, useRegex: true);
            Assert.AreEqual(1, filtered.Count);
            Assert.AreEqual("UI", filtered[0].Channel);

            buf.CopyFilteredTo(filtered, true, true, true, searchQuery: "!Audio", collapse: false);
            Assert.AreEqual(2, filtered.Count);

            // 4. Memory Leak Diff Baseline + 6-file Bug Report + History
            using (var sampler = new DebugProfilerSampler())
            {
                sampler.Tick(0.3f);
                var baseline = sampler.CaptureBaseline();
                Assert.IsTrue(baseline.Valid);
                Assert.IsTrue(sampler.FormatBaselineDelta().Contains("Alloc RAM"));

                string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gc_pro_report_{Guid.NewGuid():N}");
                try
                {
                    string dir = DebugBugReporter.CaptureAsync(null, sampler, tempRoot).GetAwaiter().GetResult();
                    Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(dir, "profiler_snapshot.txt")));
                    Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(dir, "hierarchy_dump.txt")));
                    Assert.AreEqual(1, DebugBugReporter.ListReports(tempRoot).Length);
                    DebugBugReporter.DeleteReport(dir);
                    Assert.AreEqual(0, DebugBugReporter.ListReports(tempRoot).Length);
                }
                finally
                {
                    if (System.IO.Directory.Exists(tempRoot))
                        System.IO.Directory.Delete(tempRoot, recursive: true);
                }
            }

            // 5. Procedural 9-Slice DebugSkin sprites
            Assert.IsNotNull(DebugSkin.Active.Rounded10);
            Assert.IsNotNull(DebugSkin.Active.CardBorder10);
            Assert.IsNotNull(DebugSkin.Active.Pill);
            Assert.IsNotNull(DebugSkin.Active.Circle);
        }

        [Test]
        public void ProfilerSampler_AndBugReporter_CreateSnapshotFilesAndFireCallback()
        {
            using (var sampler = new DebugProfilerSampler())
            {
                Assert.IsTrue(sampler.Tick(0.3f));
                Assert.IsNotEmpty(sampler.FormatRenderTelemetry());

                string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gc_bugreport_test_{Guid.NewGuid():N}");
                string callbackPath = null;
                Action<string> handler = p => callbackPath = p;
                CoreDebug.OnBugReportCreated += handler;
                try
                {
                    // CaptureAsync in EditMode skips screenshot (Application.isPlaying == false) and writes text artifacts synchronously
                    var task = DebugBugReporter.CaptureAsync(null, sampler, tempRoot);
                    string reportDir = task.GetAwaiter().GetResult();

                    Assert.AreEqual(reportDir, callbackPath);
                    Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(reportDir, "logs.txt")));
                    Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(reportDir, "device_info.txt")));
                    Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(reportDir, "core_snapshot.txt")));
                }
                finally
                {
                    CoreDebug.OnBugReportCreated -= handler;
                    if (System.IO.Directory.Exists(tempRoot))
                        System.IO.Directory.Delete(tempRoot, recursive: true);
                }
            }
        }

        [Test]
        public void DebugUIBuilder_BuildsPureUGuiWidgets_AndDisposesTexturesCleanly()
        {
            var rootObj = new GameObject("TestDebugCanvas", typeof(RectTransform), typeof(Canvas));
            try
            {
                var rootRect = rootObj.GetComponent<RectTransform>();
                var builder = new DebugUIBuilder(rootRect, "Demo Cheats");
                bool clicked = false;
                bool toggled = false;

                builder.Foldout(true)
                       .Label(out var statusTxt, 12, FontStyle.Bold, 24f)
                       .Button("TestBtn", () => clicked = true)
                       .DangerButton("Reset", () => { })
                       .Toggle("God Mode", false, v => toggled = v, out var tog)
                       .InfoRow("Player", "10001")
                       .StatusBadge("Server", "ONLINE", Color.green)
                       .ProgressBar("XP", 50f, 100f, Color.blue)
                       .ResourceBar("Gold", 1250000L, 2000000L, Color.yellow, Color.yellow)
                       .IntField("Level", 5, _ => { })
                       .FloatField("Damage", 12.5f, _ => { })
                       .StringField("Name", "Hero", _ => { })
                       .Vector3Field("Pos", Vector3.one, _ => { })
                       .SliderField("Speed", 6f, 0f, 20f, _ => { })
                       .DropdownField("Mode", new[] { "Normal", "Hard" }, 0, _ => { })
                       .ColorField("Tint", Color.cyan, _ => { })
                       .Table(new[] { "Item", "Qty" }, new[,] { { "Sword", "1" }, { "Potion", "5" } })
                       .Sparkline("FPS", new[] { 58f, 60f, 59f, 60f }, Color.cyan, out var spark);

                Assert.IsNotNull(statusTxt);
                Assert.IsNotNull(spark);
                Assert.IsNotNull(spark.texture);

                // Invoke button & toggle
                var btn = builder.Content.Find("Btn_TestBtn").GetComponent<UnityEngine.UI.Button>();
                btn.onClick.Invoke();
                Assert.IsTrue(clicked);

                tog.isOn = true;
                Assert.IsTrue(toggled);

                builder.DisposeTextures();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(rootObj);
            }
        }

        [Test]
        public void PrefabPoolService_GetAllStats_TracksActiveInactiveAndPeak()
        {
            var assets = new ResourcesAssetProvider();
            var pool = new PrefabPoolService(assets);
            var prefab = new GameObject("TestBulletPrefab");
            prefab.SetActive(false);

            try
            {
                pool.Prewarm("bullet_test", prefab, count: 3, group: "Combat");
                var a = pool.Spawn("bullet_test");
                var b = pool.Spawn("bullet_test");
                pool.Despawn(a);

                var all = pool.GetAllStats();
                Assert.AreEqual(1, all.Count);
                Assert.AreEqual("bullet_test", all[0].Name);
                Assert.AreEqual("Combat", all[0].Group);
                Assert.AreEqual(1, all[0].ActiveCount);
                Assert.AreEqual(2, all[0].InactiveCount);
                Assert.AreEqual(3, all[0].TotalCount);
                Assert.AreEqual(2, all[0].PeakActiveCount);

                pool.Despawn(b);
            }
            finally
            {
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }

        [Test]
        public void DebugFilter_SourceTreeScanner_CustomAttribute_DeadMethod_Presets_AndMuteRules_WorkCleanly()
        {
            string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gc_dbgfilter_{Guid.NewGuid():N}");
            string assetsDir = System.IO.Path.Combine(tempRoot, "Assets");
            string scriptsDir = System.IO.Path.Combine(assetsDir, "TankGame", "Scripts");
            System.IO.Directory.CreateDirectory(scriptsDir);

            try
            {
                // Custom [DebugFilter] logger wrapper
                System.IO.File.WriteAllText(System.IO.Path.Combine(scriptsDir, "MyLogger.cs"), @"
using GameCore.DebugTools;
using UnityEngine;
public static class MyLogger
{
    [DebugFilter(DebugFilterLogKind.Log)]
    public static void Success(string msg) { Debug.Log(msg); }
}");

                // Consumer script with Debug.Log*, multi-line Debug.Log, Debug.Assert, custom [DebugFilter] call, and an unused dead method
                string tankPath = System.IO.Path.Combine(scriptsDir, "TankShooting.cs");
                string originalTankCode = @"
using UnityEngine;
public class TankShooting : MonoBehaviour
{
    void Start()
    {
        Debug.Log(
            ""<color=green>SYSTEMS ONLINE</color>"",
            this);
        MyLogger.Success(""Tank ready"");
        Fire();
    }

    void Fire()
    {
        Debug.LogWarning(""MUZZLE FLASH"");
        Debug.LogError(""OVERHEAT!"");
        Debug.Assert(true, ""Ammo positive"");
    }

    private void DeadUnusedHelper()
    {
        Debug.Log(""Never called anywhere"");
    }
}";
                System.IO.File.WriteAllText(tankPath, originalTankCode);

                var scan = GameCore.DebugTools.Editor.DebugFilterScanner.ScanProject(assetsDir, includeLocalPackages: false);
                Assert.AreEqual(2, scan.TotalScriptsWithLogs);

                var tankScript = scan.AllScripts.FirstOrDefault(s => s.ScriptName == "TankShooting");
                Assert.IsNotNull(tankScript);
                Assert.AreEqual(3, tankScript.LogCount);    // Multi-line Debug.Log + MyLogger.Success + DeadUnusedHelper
                Assert.AreEqual(1, tankScript.WarnCount);   // Debug.LogWarning
                Assert.AreEqual(1, tankScript.ErrorCount);  // Debug.LogError
                Assert.AreEqual(1, tankScript.AssertCount); // Debug.Assert

                var startM = tankScript.Methods.First(m => m.MethodName == "Start");
                var fireM = tankScript.Methods.First(m => m.MethodName == "Fire");
                var deadM = tankScript.Methods.First(m => m.MethodName == "DeadUnusedHelper");
                Assert.IsFalse(startM.IsLikelyUnused);
                Assert.IsFalse(fireM.IsLikelyUnused);
                Assert.IsTrue(deadM.IsLikelyUnused);

                // Multi-line statement span verified!
                var multiLineSite = startM.Logs[0];
                Assert.Greater(multiLineSite.EndLineNumber, multiLineSite.LineNumber);

                // Tri-state mute, Line-Drift Tolerance, Live Hits, Presets, Script Visibility Filter & Undoable Multi-Line Delete
                string stateFile = System.IO.Path.Combine(tempRoot, "state.json");
                var state = new GameCore.DebugTools.Editor.DebugFilterState(stateFile);
                state.SetMethodEnabled(fireM, false);
                Assert.AreEqual((0, 3), state.CountActive(fireM));
                Assert.AreEqual((3, 6), state.CountActive(tankScript));
                Assert.IsTrue(state.ShouldSuppress(fireM.Logs[0].AssetPath, fireM.Logs[0].LineNumber));
                // Line-drift fallback: shifted by +7 lines inside same method still suppressed!
                Assert.IsTrue(state.ShouldSuppress(fireM.Logs[0].AssetPath, fireM.Logs[0].LineNumber + 7, "Fire", "MUZZLE FLASH"));

                // Live PlayMode hit counter
                state.RecordHit(multiLineSite.AssetPath, multiLineSite.LineNumber);
                state.RecordHit(multiLineSite.AssetPath, multiLineSite.LineNumber);
                Assert.AreEqual(2, state.GetHitCount(multiLineSite));
                state.ClearHitCounts();
                Assert.AreEqual(0, state.GetHitCount(multiLineSite));

                state.SavePreset("QuietFire");
                state.ResetAll();
                Assert.AreEqual(0, state.MutedCount);
                Assert.IsTrue(state.ApplyPreset("QuietFire"));
                Assert.AreEqual(3, state.MutedCount);

                state.SetScriptVisibleInWindow(tankScript.AssetPath, false);
                Assert.IsFalse(state.IsScriptVisibleInWindow(tankScript.AssetPath));

                var reloaded = GameCore.DebugTools.Editor.DebugFilterState.Load(stateFile);
                Assert.AreEqual(3, reloaded.MutedCount);
                Assert.IsFalse(reloaded.IsScriptVisibleInWindow(tankScript.AssetPath));
                Assert.AreEqual(1, reloaded.Presets.Count);

                // Undoable Multi-Line Delete + Byte-for-Byte Restore!
                string undoDir = System.IO.Path.Combine(tempRoot, "undo");
                int deleted = state.DeleteLogLinesWithUndo(new[] { multiLineSite }, undoDir, refreshAssetDb: false);
                Assert.AreEqual(1, deleted);
                Assert.IsTrue(state.CanUndoLastDelete);
                Assert.IsFalse(System.IO.File.ReadAllText(tankPath).Contains("SYSTEMS ONLINE"));

                int restored = state.UndoLastDelete(refreshAssetDb: false);
                Assert.AreEqual(1, restored);
                Assert.IsTrue(System.IO.File.ReadAllText(tankPath).Contains("SYSTEMS ONLINE"));
            }
            finally
            {
                if (System.IO.Directory.Exists(tempRoot))
                    System.IO.Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
