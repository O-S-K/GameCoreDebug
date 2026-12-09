#if UNITY_EDITOR
using System.IO;
using GameCore.DebugTools;
using GameCore.Editor.Dashboard;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Auto-registered Debug & QA Tools tab inside the unified GameCore Studio Hub.
    /// </summary>
    public sealed class DebugDashboardTab : IGameCoreDashboardTab
    {
        public string Id => "debug.tools";
        public string Title => "Debug & QA Tools";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Debug;
        public int Order => 0;

        public string BadgeText
        {
            get
            {
                var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
                return GameCoreDebugMenu.HasDefine(target, GameCoreDebugMenu.DefineSymbol) ? "DEV ON" : "CLEAN";
            }
        }

        public void OnEnable() { }
        public void OnDisable() { }
        public void OnInspectorUpdate() { }

        public void OnGUI()
        {
            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            bool hasDefine = GameCoreDebugMenu.HasDefine(target, GameCoreDebugMenu.DefineSymbol);

            GameCoreDashboardStyles.BeginCard(
                "Build Symbol Status (GAMECORE_DEBUG)",
                "Runtime Debug Overlay, Console, Cheats, and Hierarchy Inspector are zero-overhead stripped when GAMECORE_DEBUG is OFF in Release builds.");

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField($"Active Target ({target.TargetName})", EditorStyles.boldLabel, GUILayout.Width(200f));
            GameCoreDashboardStyles.DrawStatusPill(
                hasDefine ? "GAMECORE_DEBUG ENABLED" : "STRIPPED (RELEASE SAFE)",
                hasDefine ? new Color(0.76f, 0.50f, 0.12f) : new Color(0.18f, 0.56f, 0.34f));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(6f);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(hasDefine ? "Strip GAMECORE_DEBUG (Release)" : "Enable GAMECORE_DEBUG (QA)", GUILayout.Height(26f)))
                GameCoreDebugMenu.ToggleDebugSymbol();
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();

            GameCoreDashboardStyles.BeginCard(
                "Editor Debug Windows",
                "Source-level Debug Filter, Log Channels, and Project Log Auditor.");

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Debug Filter", GUILayout.Height(28f)))
                DebugFilterWindow.Open();
            if (GUILayout.Button("Open Log Channels", GUILayout.Height(28f)))
                LogChannelFilterWindow.Open();
            if (GUILayout.Button("Open Log Auditor", GUILayout.Height(28f)))
                ProjectDebugLogAuditorWindow.Open();
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();

            GameCoreDashboardStyles.BeginCard(
                "Local QA Bug Reports",
                "Captured 6-file diagnostic bundles (screenshot, logs, device info, profiler, core snapshot, hierarchy dump).");

            string reportsRoot = Path.Combine(Application.persistentDataPath, "BugReports");
            bool exists = Directory.Exists(reportsRoot);
            int count = exists ? Directory.GetDirectories(reportsRoot, "Report_*").Length : 0;

            EditorGUILayout.LabelField("Reports Directory", reportsRoot, GameCoreDashboardStyles.MutedLabel);
            EditorGUILayout.LabelField("Captured Reports", count.ToString());

            EditorGUILayout.Space(4f);
            if (GUILayout.Button("Reveal BugReports Folder", GUILayout.Width(180f)))
            {
                if (!Directory.Exists(reportsRoot))
                    Directory.CreateDirectory(reportsRoot);
                EditorUtility.RevealInFinder(reportsRoot);
            }

            GameCoreDashboardStyles.EndCard();

            GameCoreDashboardStyles.BeginCard(
                "QA Webhook Sink (Telegram Bot / Discord / Custom)",
                "Optional 1-tap upload of Bug Reports (summary + screenshot + logs) from QA devices straight to Telegram or Discord.");

            var cfg = DebugWebhookConfigSO.LoadFromResources();
            if (cfg == null)
            {
                EditorGUILayout.HelpBox("No Resources/GameCoreDebugWebhookConfig.asset found. Create one to enable Telegram / Discord QA uploads.", MessageType.Info);
                if (GUILayout.Button("Create QA Webhook Config Asset", GUILayout.Width(220f)))
                {
                    const string resDir = "Assets/Resources";
                    if (!Directory.Exists(resDir)) Directory.CreateDirectory(resDir);
                    string path = $"{resDir}/{DebugWebhookConfigSO.DefaultResourceName}.asset";
                    var created = ScriptableObject.CreateInstance<DebugWebhookConfigSO>();
                    AssetDatabase.CreateAsset(created, path);
                    AssetDatabase.SaveAssets();
                    Selection.activeObject = created;
                    EditorGUIUtility.PingObject(created);
                }
            }
            else
            {
                EditorGUILayout.BeginHorizontal();
                string statusText = cfg.IsValid
                    ? $"ENABLED • {cfg.Provider} ({cfg.ChannelLabel})"
                    : $"Disabled / Incomplete ({cfg.Provider})";
                EditorGUILayout.LabelField("Status", statusText);
                if (GUILayout.Button("Select Config Asset", GUILayout.Width(150f)))
                {
                    Selection.activeObject = cfg;
                    EditorGUIUtility.PingObject(cfg);
                }
                EditorGUILayout.EndHorizontal();
            }

            GameCoreDashboardStyles.EndCard();
        }
    }
}
#endif
